using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ManagedWinapi.Windows;
using Microsoft.Win32;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Models;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    public class PersistentWindowProcessor : IDisposable
    {
        #region Constants
        private const int DelayedCaptureTimeMs = 3000;
        private const int DisplayChangeStabilizationMs = 15000;
        private const int ResumeSequenceDelayMs = 12000;
        private const int MinDisplayChangeWaitMs = 15000;
        private const int IgnoreCaptureLogThrottleMs = 1000;
        private const int WindowMoveLogThrottleMs = 500;
        #endregion

        #region Fields
        private readonly Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>> monitorApplications;

        private readonly object displayChangeLock = new object();

        // Event handlers
        private EventHandler displaySettingsChangingHandler;
        private EventHandler displaySettingsChangedHandler;
        private PowerModeChangedEventHandler powerModeChangedHandler;
        private SessionSwitchEventHandler sessionSwitchEventHandler;

        // Window event hooks
        private readonly List<IntPtr> winEventHookHandles = new List<IntPtr>();
        private readonly User32.WinEventDelegate winEventsCaptureDelegate;

        // State tracking
        private bool isSessionLocked = false;
        private bool isRestoring = false;
        private bool ignoreCaptureRequests = false;
        private bool isDisplayChanging = false;
        private DateTime lastDisplayChange = DateTime.MinValue;

        // Throttling for log messages
        private DateTime lastIgnoreCaptureLogTime = DateTime.MinValue;
        private int ignoreCaptureLogCount = 0;

        // Window movement tracking (unused - consider removing)
        private readonly Dictionary<IntPtr, DateTime> lastWindowMoveLogTime = new Dictionary<IntPtr, DateTime>();
        private readonly Dictionary<IntPtr, RECT> lastWindowMovePosition = new Dictionary<IntPtr, RECT>();

        // Timers
        private Timer delayedCaptureTimer;
        #endregion

        public PersistentWindowProcessor()
        {
            monitorApplications = new Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>>();
            CreateEventHandlers();
            winEventsCaptureDelegate = WinEventProc;

            delayedCaptureTimer = new Timer(state =>
            {
                Log.Trace("Delayed capture timer triggered");
                BeginCaptureApplicationsOnCurrentDisplays();
            });
        }

        /**
         * Create event handlers needed to detect various state changes that affect window capture.
         * This is done explicitly with assigned fields to allow proper disposal. According to the
         * documentation, if not properly disposed, there will be leaks (although I'm skeptical for
         * this use case, since they live the lifetime of the process).
         */
        private void CreateEventHandlers()
        {
            displaySettingsChangingHandler = (s, e) =>
            {
                Log.Trace("Display settings changing handler invoked");
                isDisplayChanging = true;
                lastDisplayChange = DateTime.Now;
                ignoreCaptureRequests = true;
                CancelDelayedCapture();
            };

            displaySettingsChangedHandler = (s, e) =>
            {
                Log.Trace("Display settings changed");
                lastDisplayChange = DateTime.Now;
                StateDetector.WaitForWindowStabilization(() =>
                {
                    BeginRestoreApplicationsOnCurrentDisplays();
                    
                    // Reset display changing flag after stabilization period
                    var resetTimer = new Timer(state =>
                    {
                        Log.Trace("Display change sequence considered complete, re-enabling normal capture timing");
                        isDisplayChanging = false;
                    }, null, DisplayChangeStabilizationMs, Timeout.Infinite);
                });
            };

            powerModeChangedHandler = (s, e) =>
            {
                switch (e.Mode)
                {
                    case PowerModes.Suspend:
                        Log.Info("System Suspending");
                        break;

                    case PowerModes.Resume:
                        Log.Info("System Resuming");
                        isDisplayChanging = true;
                        lastDisplayChange = DateTime.Now;
                        ignoreCaptureRequests = true;
                        CancelDelayedCapture();
                        BeginRestoreApplicationsOnCurrentDisplays();
                        
                        var resetTimer = new Timer(state =>
                        {
                            Log.Trace("Resume sequence considered complete, re-enabling normal capture timing");
                            isDisplayChanging = false;
                        }, null, ResumeSequenceDelayMs, Timeout.Infinite);
                        break;

                    default:
                        Log.Trace("Unhandled power mode change: {0}", e.Mode);
                        break;
                }
            };

            sessionSwitchEventHandler = (sender, args) =>
            {
                if (args.Reason == SessionSwitchReason.SessionLock)
                {
                    Log.Trace("Session locked");
                    isSessionLocked = true;
                } 
                else if (args.Reason == SessionSwitchReason.SessionUnlock)
                {
                    Log.Trace("Session unlocked");
                    isSessionLocked = false;
                }
            };
        }

        public void Start()
        {
            CaptureApplicationsOnCurrentDisplays(initialCapture: true);

            Log.Info("Attaching event handlers");
            SystemEvents.DisplaySettingsChanging += displaySettingsChangingHandler;
            SystemEvents.DisplaySettingsChanged += displaySettingsChangedHandler;
            SystemEvents.PowerModeChanged += powerModeChangedHandler;
            SystemEvents.SessionSwitch += sessionSwitchEventHandler;

            // Attach essential window event hooks for performance
            AttachWindowEventHooks();
        }

        private void AttachWindowEventHooks()
        {
            // Movement or resizing of a window has finished
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND,
                (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero,
                winEventsCaptureDelegate,
                0, 0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Window focus changes (covers most snaps and minimize/restore)
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_FOREGROUND,
                (uint)User32Events.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                winEventsCaptureDelegate,
                0, 0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Window minimization/maximization events
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_MINIMIZESTART,
                (uint)User32Events.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero,
                winEventsCaptureDelegate,
                0, 0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));
        }

        private bool IsCaptureAllowed()
        {
            // Don't capture during session lock, restoration, or when explicitly ignoring
            if (isSessionLocked || ignoreCaptureRequests || isRestoring)
                return false;
                
            // During display changes, be extra cautious about capturing too soon
            if (isDisplayChanging)
            {
                var timeSinceDisplayChange = DateTime.Now - lastDisplayChange;
                
                if (timeSinceDisplayChange.TotalMilliseconds < MinDisplayChangeWaitMs)
                {
                    Log.Trace("Delaying capture - only {0}ms since display change (need {1}ms)", 
                        (int)timeSinceDisplayChange.TotalMilliseconds, MinDisplayChangeWaitMs);
                    return false;
                }
            }
            
            return true;
        }

        /// <summary>
        /// Manually captures the current window layout for the active display configuration.
        /// This forces capture of all windows regardless of whether they've changed.
        /// </summary>
        public void ForceCaptureLayout()
        {
            Log.Info("=== MANUAL CAPTURE REQUESTED ===");
            
            LogCurrentState();
            
            lock (displayChangeLock)
            {
                // Force immediate capture of all windows without waiting for stabilization
                CaptureApplicationsOnCurrentDisplays(initialCapture: false, forceCapture: true);
            }
            
            Log.Info("=== MANUAL CAPTURE COMPLETED ===");
            LogSavedLayouts();
        }
        
        /// <summary>
        /// Logs current display and window state for debugging purposes.
        /// </summary>
        public void LogCurrentState()
        {
            try
            {
                DiagnosticHelper.LogDisplayConfiguration();
                DiagnosticHelper.LogCurrentWindows();
                
                Log.Info("=== Saved Layouts Summary ===");
                Log.Info("Total saved display configurations: {0}", monitorApplications.Count);
                foreach (var config in monitorApplications)
                {
                    Log.Info("Config '{0}': {1} windows", config.Key, config.Value.Count);
                }
                Log.Info("============================");
            }
            catch (Exception ex)
            {
                Log.Error("Error logging current state: {0}", ex.ToString());
            }
        }
        
        /// <summary>
        /// Logs saved window layouts for debugging purposes.
        /// </summary>
        public void LogSavedLayouts()
        {
            DiagnosticHelper.LogSavedLayouts(monitorApplications);
        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            // Light debug logging for move completion events only
            if (Log.IsTraceEnabled && hwnd != IntPtr.Zero && eventType == (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND)
            {
                try
                {
                    var window = new SystemWindow(hwnd);
                    if (window.Visible && !string.IsNullOrEmpty(window.Title) && window.Title.Length < 100)
                    {
                        Log.Trace("Window move completed: {0}", window.Process.ProcessName);
                    }
                }
                catch
                {
                    // Ignore errors during debug logging
                }
            }

            // Don't trigger capture requests during restoration
            if (!isRestoring)
            {
                RestartDelayedCapture();
            }
        }

        //private void WinEventProcDebug(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        //    uint dwEventThread, uint dwmsEventTime)
        //{
        //    if (eventType == 0x0000800b || // EVENT_OBJECT_LOCATIONCHANGE
        //        eventType == 0x0000800c || // EVENT_OBJECT_NAMECHANGE
        //        eventType == 0x00008004 || // EVENT_OBJECT_REORDER
        //        eventType == 0x0000800e ||
        //        eventType >= 0x7500 && eventType <= 0x75FF) return;

        //    Console.WriteLine("WinEvent received. Type: {0:x8}, Window: {1:x8}", eventType, hwnd.ToInt32());
        //}

        //private void IgnoreCaptureUntilWindowsStable()
        //{
        //    Log.Trace("Ignoring captures until windows stabilize...");
        //    this.ignoreCaptureRequests = true;
        //    StateDetector.WaitForWindowStabilization(() =>
        //    {
        //        Log.Trace("Windows stabilized. Resuming allow capture of window positions.");
        //        this.ignoreCaptureRequests = false;
        //    });
        //}

        /**
         * Primary method to begin a capture. Calling this multiple times will defer the capture, effectively
         * preventing unnecessary processing. A "debouncing" technique.
         */
        private void RestartDelayedCapture()
        {
            if (ignoreCaptureRequests)
            {
                // Throttle log messages to prevent tight loops
                var now = DateTime.Now;
                var timeSinceLastLog = now - lastIgnoreCaptureLogTime;
                
                if (timeSinceLastLog.TotalMilliseconds >= IgnoreCaptureLogThrottleMs)
                {
                    if (ignoreCaptureLogCount > 0)
                    {
                        Log.Trace("Can't restart delayed capture. Currently ignoring capture requests. (suppressed {0} similar messages)", ignoreCaptureLogCount);
                        ignoreCaptureLogCount = 0;
                    }
                    else
                    {
                        Log.Trace("Can't restart delayed capture. Currently ignoring capture requests.");
                    }
                    lastIgnoreCaptureLogTime = now;
                }
                else
                {
                    ignoreCaptureLogCount++;
                }
                return;
            }

            // Reset throttling counters when we're not ignoring capture requests
            ignoreCaptureLogCount = 0;
            lastIgnoreCaptureLogTime = DateTime.MinValue;

            delayedCaptureTimer.Change(DelayedCaptureTimeMs, Timeout.Infinite);
        }

        /**
         * Under some circumstances (such as after display changes) we want to cancel any pending capture that
         * may have triggered. This is most beneficial after display change to "throw away" any captures
         * that were initiated by rogue events that happened before we are notified of the display settings change.
         */
        private void CancelDelayedCapture()
        {
            Log.Trace("Cancelling delayed capture if pending");
            delayedCaptureTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void BeginCaptureApplicationsOnCurrentDisplays()
        {
            if (!IsCaptureAllowed())
            {
                Log.Trace("Ignoring capture request... IsCaptureAllowed() returned false");
                return;
            }

            var thread = new Thread(() =>
            {
                StateDetector.WaitForWindowStabilization(() =>
                {
                    CaptureApplicationsOnCurrentDisplays();
                });
            })
            {
                IsBackground = true,
                Name = "PersistentWindowProcessor.BeginCaptureApplicationsOnCurrentDisplays()"
            };
            thread.Start();
        }

        private void CaptureApplicationsOnCurrentDisplays(string displayKey = null, bool initialCapture = false, bool forceCapture = false)
        {            
            lock(displayChangeLock)
            {
                if (displayKey == null)
                {
                    DesktopDisplayMetrics metrics = DesktopDisplayMetrics.AcquireMetrics();
                    displayKey = metrics.Key;
                }

                if (!monitorApplications.ContainsKey(displayKey))
                {
                    monitorApplications.Add(displayKey, new SortedDictionary<string, ApplicationDisplayMetrics>());
                }

                List<string> updateLogs = new List<string>();
                List<ApplicationDisplayMetrics> updateApps = new List<ApplicationDisplayMetrics>();
                var appWindows =  WindowHelper.CaptureWindowsOfInterest();
                foreach (var window in appWindows)
                {
                    ApplicationDisplayMetrics curDisplayMetrics = null;
                    bool shouldCapture = HasWindowChanged(displayKey, window, out curDisplayMetrics, forceCapture);
                    
                    if (forceCapture || shouldCapture)
                    {
                        // Always update the stored metrics when force capturing or when changes detected
                        if (curDisplayMetrics != null)
                        {
                            monitorApplications[displayKey][curDisplayMetrics.Key] = curDisplayMetrics;
                        }
                        
                        updateApps.Add(curDisplayMetrics);
                        string log = string.Format("Captured {0} at ({1}, {2}) of size {3} x {4} V:{5} - {6}",
                            curDisplayMetrics,
                            curDisplayMetrics.ScreenPosition.Left,
                            curDisplayMetrics.ScreenPosition.Top,
                            curDisplayMetrics.ScreenPosition.Width,
                            curDisplayMetrics.ScreenPosition.Height,
                            window.Visible,
                            window.Title
                            );
                        string log2 = string.Format(" | WindowPlacement.NormalPosition at ({0}, {1}) of size {2} x {3}",
                            curDisplayMetrics.WindowPlacement.NormalPosition.Left,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Top,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Width,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Height
                            );
                        updateLogs.Add(log + log2);
                    }
                }

                Log.Trace("{0}{1}Capturing windows for display setting {2}", 
                    initialCapture ? "Initial " : "", 
                    forceCapture ? "Force " : "",
                    displayKey);

                if (updateApps.Count > 0)
                {
                    // Log captured windows in a clean format
                    foreach (string logEntry in updateLogs)
                    {
                        Log.Trace(logEntry);
                    }
                    Log.Trace("{0} windows captured", updateApps.Count);
                }
                else
                {
                    Log.Trace("No window changes detected");
                }
            }
        }

        private bool HasWindowChanged(string displayKey, SystemWindow window, out ApplicationDisplayMetrics curDisplayMetrics, bool forceUpdate = false)
        {
            var windowPlacement = new WindowPlacement();
            User32.GetWindowPlacement(window.HWnd, ref windowPlacement);

            // Need to get the "real" screen position that takes into account the snapped or maximized state. "NormalPosition" is used when a restore occurs
            // or when the user drags the window out of the snapped sate to 'restore' it back to what it was before. (It's a feature!)
            var screenPosition = new RECT();
            User32.GetWindowRect(window.HWnd, ref screenPosition);

            uint processId = 0;
            uint threadId = User32.GetWindowThreadProcessId(window.HWnd, out processId);

            curDisplayMetrics = new ApplicationDisplayMetrics
            {
                HWnd = window.HWnd,
#if DEBUG
                // these function calls are very cpu-intensive
                ApplicationName = window.Process.ProcessName,
#else
                ApplicationName = "",
#endif
                ProcessId = processId,

                WindowPlacement = windowPlacement,
                RecoverWindowPlacement = true,
                ScreenPosition = screenPosition
            };

            bool needUpdate = forceUpdate;
            if (!needUpdate && !monitorApplications[displayKey].ContainsKey(curDisplayMetrics.Key))
            {
                needUpdate = true;
            }
            else if (!needUpdate)
            {
                ApplicationDisplayMetrics prevDisplayMetrics = monitorApplications[displayKey][curDisplayMetrics.Key];
                if (prevDisplayMetrics.ProcessId != curDisplayMetrics.ProcessId)
                {
                    // key collision between dead window and new window with the same hwnd
                    monitorApplications[displayKey].Remove(curDisplayMetrics.Key);
                    needUpdate = true;
                }
                else if (!prevDisplayMetrics.ScreenPosition.Equals(curDisplayMetrics.ScreenPosition))
                {
                    needUpdate = true;

                    Log.Trace("Window position changed for: {0} {1} {2}.",
                        window.Process.ProcessName, processId, window.HWnd.ToString("X8"));
                }
                else if (!prevDisplayMetrics.EqualPlacement(curDisplayMetrics))
                {
                    needUpdate = true;

                    Log.Trace("Window placement changed for: {0} {1} {2}.",
                        window.Process.ProcessName, processId, window.HWnd.ToString("X8"));

                    //string log = string.Format("prev WindowPlacement ({0}, {1}) of size {2} x {3}",
                    //    prevDisplayMetrics.WindowPlacement.NormalPosition.Left,
                    //    prevDisplayMetrics.WindowPlacement.NormalPosition.Top,
                    //    prevDisplayMetrics.WindowPlacement.NormalPosition.Width,
                    //    prevDisplayMetrics.WindowPlacement.NormalPosition.Height
                    //    );

                    //string log2 = string.Format("\ncur  WindowPlacement ({0}, {1}) of size {2} x {3}",
                    //    curDisplayMetrics.WindowPlacement.NormalPosition.Left,
                    //    curDisplayMetrics.WindowPlacement.NormalPosition.Top,
                    //    curDisplayMetrics.WindowPlacement.NormalPosition.Width,
                    //    curDisplayMetrics.WindowPlacement.NormalPosition.Height
                    //    );
                    //Log.Trace("{0}", log + log2);
                }
            }

            return needUpdate;
        }

        private void BeginRestoreApplicationsOnCurrentDisplays()
        {
            if (isRestoring) 
            {
                Log.Trace("Restoration already in progress, skipping duplicate request");
                return;
            }
            
            isRestoring = true;
            Log.Trace("Starting restoration process, setting ignoreCaptureRequests=true");
            ignoreCaptureRequests = true;

            var thread = new Thread(() => 
            {
                try
                {
                    Log.Trace("Restoration thread started, beginning restoration directly (no additional stabilization)");
                    RestoreApplicationsOnCurrentDisplays();
                    Log.Trace("Restoration completed successfully");
                }
                catch (Exception ex)
                {
                    Log.Error("Error during window restoration: {0}", ex.ToString());
                }
                finally
                {
                    ResetRestorationState();
                }
            })
            {
                IsBackground = true,
                Name = "PersistentWindowProcessor.RestoreApplicationsOnCurrentDisplays()"
            };
            thread.Start();
        }

        private void ResetRestorationState()
        {
            Log.Trace("Restoration cleanup: resetting flags");
            isRestoring = false;
            ignoreCaptureRequests = false;
            Log.Info("Restoration process completed, capture requests re-enabled");
            
            // Only schedule immediate capture if we're not in the middle of display changes
            if (!isDisplayChanging)
            {
                Log.Trace("Scheduling normal post-restoration capture");
                RestartDelayedCapture();
            }
            else
            {
                Log.Trace("Skipping post-restoration capture - display change in progress");
                var timeSinceDisplayChange = DateTime.Now - lastDisplayChange;
                Log.Trace("Time since last display change: {0}ms", timeSinceDisplayChange.TotalMilliseconds);
            }
        }

        private void RestoreApplicationsOnCurrentDisplays(string displayKey = null)
        {

            lock (displayChangeLock)
            {
                if (displayKey == null)
                {
                    DesktopDisplayMetrics metrics = DesktopDisplayMetrics.AcquireMetrics();
                    displayKey = metrics.Key;
                }

                string matchingDisplayKey = displayKey;
                
                if (!monitorApplications.ContainsKey(displayKey)
                    || monitorApplications[displayKey].Count == 0)
                {
                    // Try to find a similar display configuration (for A/B switch tolerance)
                    DesktopDisplayMetrics currentMetrics = DesktopDisplayMetrics.AcquireMetrics();
                    matchingDisplayKey = DiagnosticHelper.FindSimilarDisplayConfiguration(monitorApplications, currentMetrics);
                    
                    if (matchingDisplayKey == null)
                    {
                        Log.Trace("Unknown display configuration {0} and no similar configuration found", displayKey);
                        return;
                    }
                    else
                    {
                        Log.Info("Using similar display configuration {0} for restoration (current: {1})", matchingDisplayKey, displayKey);
                    }
                }

                Log.Info("Restoring applications for {0}", matchingDisplayKey);
                Log.Debug("Available saved windows: {0}", monitorApplications[matchingDisplayKey].Count);
                foreach (var savedWindow in monitorApplications[matchingDisplayKey].Take(5))
                {
                    Log.Debug("  Saved window key: {0}", savedWindow.Key);
                }
                
                int successCount = 0;
                int failureCount = 0;
                int accessDeniedCount = 0;
                int currentWindowCount = 0;
                int matchedWindowCount = 0;

                foreach (var window in WindowHelper.CaptureWindowsOfInterest())
                {
                    currentWindowCount++;
                    var procName = window.Process.ProcessName;
                    if (procName.Contains("CodeSetup")) // SFA: What's this about??? seems almost too specific!
                    {
                        // prevent hang in SetWindowPlacement()
                        continue;
                    }

                    var applicationKey = ApplicationDisplayMetrics.GetKey(window.HWnd, window.Process.ProcessName);
                    Log.Debug("Checking current window key: {0} (Process: {1})", applicationKey, procName);

                    if (monitorApplications[matchingDisplayKey].ContainsKey(applicationKey))
                    {
                        matchedWindowCount++;
                        Log.Debug("Found matching saved window for: {0}", applicationKey);
                        var prevDisplayMetrics = monitorApplications[matchingDisplayKey][applicationKey];
                        var windowPlacement = prevDisplayMetrics.WindowPlacement;

                        ApplicationDisplayMetrics curDisplayMetrics = null;
                        // For restoration, we always want to attempt to restore the window to its saved position
                        // Don't skip based on HasWindowChanged - that's for capture logic, not restoration
                        HasWindowChanged(matchingDisplayKey, window, out curDisplayMetrics, false); // Get current metrics for comparison
                        
                        Log.Debug("Attempting to restore window: {0} from saved position [{1},{2}] to current [{3},{4}]",
                            applicationKey,
                            prevDisplayMetrics.WindowPlacement.NormalPosition.Left,
                            prevDisplayMetrics.WindowPlacement.NormalPosition.Top,
                            curDisplayMetrics?.WindowPlacement.NormalPosition.Left ?? 0,
                            curDisplayMetrics?.WindowPlacement.NormalPosition.Top ?? 0);

                        bool windowRestored = false;
                        try
                        {
                            // SetWindowPlacement will "place" the window on the correct screen based on its normal position.
                            // If the state isn't "normal/restored" the window will appear not to actually move. To solve this
                            // either a quick switch from 'restore' to whatever the target state is, or using another API
                            // to position the window.
                            bool success;
                            if (windowPlacement.ShowCmd != ShowWindowCommands.Normal)
                            {
                                var prevCmd = windowPlacement.ShowCmd;
                                windowPlacement.ShowCmd = ShowWindowCommands.Normal;
                                success = CheckWin32ErrorWithContext(User32.SetWindowPlacement(window.HWnd, ref windowPlacement), 
                                    window.Process.ProcessName, "SetWindowPlacement (toggle to normal)", ref accessDeniedCount);
                                windowPlacement.ShowCmd = prevCmd;

                                Log.Trace("Toggling to normal window state for: ({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                    window.Process.ProcessName,
                                    windowPlacement.NormalPosition.Left,
                                    windowPlacement.NormalPosition.Top,
                                    windowPlacement.NormalPosition.Width,
                                    windowPlacement.NormalPosition.Height,
                                    success);
                            }

                            // Set final window placement data - sets "normal" position for all windows (used for de-snapping and screen ID'ing)
                            success = CheckWin32ErrorWithContext(User32.SetWindowPlacement(window.HWnd, ref windowPlacement),
                                window.Process.ProcessName, "SetWindowPlacement", ref accessDeniedCount);

                            Log.Trace("SetWindowPlacement({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                window.Process.ProcessName,
                                windowPlacement.NormalPosition.Left,
                                windowPlacement.NormalPosition.Top,
                                windowPlacement.NormalPosition.Width,
                                windowPlacement.NormalPosition.Height,
                                success);
                            
                            // For any windows not maximized or minimized, use async positioning for better performance
                            // (Remember: NormalPosition is used when the user wants to *restore* from the snapped position when dragging)
                            if (windowPlacement.ShowCmd != ShowWindowCommands.ShowMinimized &&
                                windowPlacement.ShowCmd != ShowWindowCommands.ShowMaximized)
                            {
                                var rect = prevDisplayMetrics.ScreenPosition;
                                // Use async positioning to speed up restoration when multiple windows need moving
                                success = User32.SetWindowPos(
                                    window.HWnd,
                                    IntPtr.Zero,
                                    rect.Left,
                                    rect.Top,
                                    rect.Width,
                                    rect.Height,
                                    (uint)(SetWindowPosFlags.IgnoreZOrder
                                           | SetWindowPosFlags.AsynchronousWindowPosition
                                           | SetWindowPosFlags.DoNotActivate)); // Don't activate to avoid focus stealing

                                CheckWin32ErrorWithContext(success, window.Process.ProcessName, "SetWindowPos", ref accessDeniedCount);

                                Log.Trace("Restoring position of non maximized/minimized window: SetWindowPos({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                    window.Process.ProcessName,
                                    rect.Left,
                                    rect.Top,
                                    rect.Width,
                                    rect.Height,
                                    success);
                            }

                            windowRestored = true;
                            successCount++;
                        }
                        catch (Exception ex)
                        {
                            Log.Error("Exception while restoring window for {0}: {1}", window.Process.ProcessName, ex.Message);
                            failureCount++;
                        }

                        if (!windowRestored)
                        {
                            failureCount++;
                        }
                    }
                }
                
                // Summary logging
                Log.Info("Restoration analysis: Found {0} current windows, {1} had saved layouts, attempting to restore {2}", 
                    currentWindowCount, matchedWindowCount, matchedWindowCount);
                    
                if (accessDeniedCount > 0)
                {
                    Log.Info("Restoration completed: {0} successful, {1} failed ({2} access denied). " +
                             "Access denied errors typically occur with elevated processes, system windows, or UWP apps.",
                        successCount, failureCount, accessDeniedCount);
                }
                else
                {
                    Log.Info("Restoration completed: {0} successful, {1} failed", successCount, failureCount);
                }
                
                Log.Trace("Restored windows position for display setting {0}", displayKey);
            }
        }

        private static bool CheckWin32ErrorWithContext(bool success, string processName, string operation, ref int accessDeniedCount)
        {
            if (!success)
            {
                int lastError = Marshal.GetLastWin32Error();
                string error = new Win32Exception(lastError).Message;
                
                if (lastError == 5) // ERROR_ACCESS_DENIED
                {
                    accessDeniedCount++;
                    Log.Debug("Access denied when trying {0} on {1} (process may be elevated or protected)", operation, processName);
                }
                else
                {
                    Log.Error("Failed {0} on {1}: {2} (Error code: {3})", operation, processName, error, lastError);
                }
            }

            return success;
        }

        private static bool CheckWin32Error(bool success)
        {
            if (!success)
            {
                string error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                Log.Error(error);
            }

            return success;
        }

        #region IDisposable
        private bool isDisposed = false; // To detect redundant calls

        protected virtual void Dispose(bool disposing)
        {
            if (!isDisposed)
            {
                if (disposing)
                {
                    if (this.displaySettingsChangedHandler != null)
                    {
                        SystemEvents.DisplaySettingsChanged -= this.displaySettingsChangedHandler;
                    }
                    if (this.powerModeChangedHandler != null)
                    {
                        SystemEvents.PowerModeChanged -= this.powerModeChangedHandler;
                    }
                }

                foreach (var handle in this.winEventHookHandles)
                {
                    User32.UnhookWinEvent(handle);
                }

                isDisposed = true;
            }
        }

        ~PersistentWindowProcessor()
        {
            Dispose(false);
        }

        void IDisposable.Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

    }

}
