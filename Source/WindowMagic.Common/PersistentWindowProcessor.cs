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
        // Increased delays for modern systems with fast GPUs and multiple high-refresh monitors
        private const int DelayedCaptureTime = 5000;

        // read and update this from a config file eventually
        private readonly Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>> monitorApplications = null;

        private readonly object displayChangeLock = new object();

        private EventHandler displaySettingsChangingHandler;
        private EventHandler displaySettingsChangedHandler;
        private PowerModeChangedEventHandler powerModeChangedHandler;
        private SessionSwitchEventHandler sessionSwitchEventHandler;

        readonly List<IntPtr> winEventHookHandles = new List<IntPtr>();
        private readonly User32.WinEventDelegate winEventsCaptureDelegate;
        // private User32.WinEventDelegate winEventDebugDelegate;

        private bool isSessionLocked = false;
        private bool isRestoring = false;

        // Force ignoring capture requests. Typically done between first point where restore needed and when restore completes.
        private bool ignoreCaptureRequests = false;

        // Throttling for "Can't restart delayed capture" log messages during restoration
        private DateTime lastIgnoreCaptureLogTime = DateTime.MinValue;
        private int ignoreCaptureLogCount = 0;
        private const int IgnoreCaptureLogThrottleMs = 1000; // Only log once per second

        // Debouncing for debug window movement logging
        private readonly Dictionary<IntPtr, DateTime> lastWindowMoveLogTime = new Dictionary<IntPtr, DateTime>();
        private readonly Dictionary<IntPtr, RECT> lastWindowMovePosition = new Dictionary<IntPtr, RECT>();
        private const int WindowMoveLogThrottleMs = 500; // Only log window moves every 500ms per window

        // Sets to true if a capture request occurs while we're currently capturing
        // private bool pendingCaptureRequest = false; // Unused - commented out

        // private Timer ignoreCaptureTimer; // Unused - commented out
        private Timer delayedCaptureTimer;

        public PersistentWindowProcessor()
        {
            monitorApplications = new Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>>();
            this.CreateEventHandlers();
            this.winEventsCaptureDelegate = WinEventProc;
            // this.winEventDebugDelegate = WinEventProcDebug;

            //this.ignoreCaptureTimer = new Timer(state =>
            //{
            //    Log.Trace("ignoreCaptureTimer done. Re-enabling capture requests.");
            //    this.ignoreCaptureRequests = false;
            //});

            this.delayedCaptureTimer = new Timer(state =>
            {
                Log.Trace("Delayed capture timer triggered");
                this.BeginCaptureApplicationsOnCurrentDisplays();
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
            this.displaySettingsChangingHandler = (s, e) =>
            {
                Log.Trace("Display settings changing handler invoked");
                this.ignoreCaptureRequests = true;
                CancelDelayedCapture(); // Throw away any pending captures
            };

            this.displaySettingsChangedHandler = (s, e) =>
            {
                Log.Trace("Display settings changed");
                StateDetector.WaitForWindowStabilization(() =>
                {
                    // CancelDelayedCapture(); // Throw away any pending captures
                    BeginRestoreApplicationsOnCurrentDisplays();
                });
            };

            this.powerModeChangedHandler = (s, e) =>
            {
                switch (e.Mode)
                {
                    case PowerModes.Suspend:
                        Log.Info("System Suspending");
                        break;

                    case PowerModes.Resume:
                        Log.Info("System Resuming");
                        this.ignoreCaptureRequests = true;
                        CancelDelayedCapture(); // Throw away any pending captures
                        BeginRestoreApplicationsOnCurrentDisplays();
                        break;

                    default:
                        Log.Trace("Unhandled power mode change: {0}", nameof(e.Mode));
                        break;
                }
            };

            this.sessionSwitchEventHandler = (sender, args) =>
            {
                if (args.Reason == SessionSwitchReason.SessionLock)
                {
                    Log.Trace("Session locked");
                    this.isSessionLocked = true;
                } 
                else if (args.Reason == SessionSwitchReason.SessionUnlock)
                {
                    Log.Trace("Session unlocked");
                    this.isSessionLocked = false;
                }
            };
        }

        public void Start()
        {
            CaptureApplicationsOnCurrentDisplays(initialCapture: true);

            Log.Info("Attaching event handlers");
            SystemEvents.DisplaySettingsChanging += this.displaySettingsChangingHandler;
            SystemEvents.DisplaySettingsChanged += this.displaySettingsChangedHandler;
            SystemEvents.PowerModeChanged += this.powerModeChangedHandler;
            SystemEvents.SessionSwitch += this.sessionSwitchEventHandler;

            // Movement or resizing of a window has finished
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND,
                (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // This seems to cover most moves involving snaps and minimize / restore
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_FOREGROUND,
                (uint)User32Events.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Any movements around clicking / dragging (in case it's missed by the other events)
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_CAPTUREEND,
                (uint)User32Events.EVENT_SYSTEM_CAPTUREEND,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Add more comprehensive window event monitoring for modern Windows
            // Window minimization/maximization events
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_MINIMIZESTART,
                (uint)User32Events.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Object location changes (covers snap operations)
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE,
                (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // Window show/hide state changes
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_OBJECT_SHOW,
                (uint)User32Events.EVENT_OBJECT_HIDE,
                IntPtr.Zero,
                this.winEventsCaptureDelegate,
                0,
                0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));


            //this.winEventsHookCaptureEnd = User32.SetWinEventHook(
            //    (uint)User32Events.EVENT_MIN,
            //    (uint)User32Events.EVENT_MAX,
            //    IntPtr.Zero,
            //    this.winEventDebugDelegate,
            //    0,
            //    0,
            //    (uint)User32Events.WINEVENT_OUTOFCONTEXT);
        }

        private bool IsCaptureAllowed()
        {
            return !(this.isSessionLocked || this.ignoreCaptureRequests || this.isRestoring);
        }

        /**
         * For manual invocation
         */
        public void ForceCaptureLayout()
        {
            lock (this.displayChangeLock)
            {
                monitorApplications.Clear();
            }
            
            BeginCaptureApplicationsOnCurrentDisplays();
        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            // Log window events for debugging (only for relevant event types) with debouncing
#if DEBUG
            if (hwnd != IntPtr.Zero && 
                (eventType == (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND ||
                 eventType == (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE))
            {
                try
                {
                    var window = new SystemWindow(hwnd);
                    if (window.Visible && !string.IsNullOrEmpty(window.Title))
                    {
                        var rect = new RECT();
                        if (User32.GetWindowRect(hwnd, ref rect))
                        {
                            var now = DateTime.Now;
                            bool shouldLog = false;
                            
                            // Check if we should log this window movement (debouncing logic)
                            if (lastWindowMoveLogTime.ContainsKey(hwnd))
                            {
                                var timeSinceLastLog = now - lastWindowMoveLogTime[hwnd];
                                var lastPosition = lastWindowMovePosition[hwnd];
                                
                                // Log if enough time has passed OR if the position has significantly changed
                                if (timeSinceLastLog.TotalMilliseconds >= WindowMoveLogThrottleMs ||
                                    Math.Abs(rect.Left - lastPosition.Left) > 5 ||
                                    Math.Abs(rect.Top - lastPosition.Top) > 5 ||
                                    Math.Abs(rect.Width - lastPosition.Width) > 5 ||
                                    Math.Abs(rect.Height - lastPosition.Height) > 5)
                                {
                                    shouldLog = true;
                                }
                            }
                            else
                            {
                                // First time seeing this window, always log
                                shouldLog = true;
                            }
                            
                            if (shouldLog)
                            {
                                Log.Trace("Window moved: {0} ({1}) to [{2},{3}]-[{4}x{5}] via event {6:X}", 
                                    window.Process.ProcessName, 
                                    window.Title.Length > 50 ? window.Title.Substring(0, 50) + "..." : window.Title,
                                    rect.Left, rect.Top, rect.Width, rect.Height, eventType);
                                
                                // Update debouncing records
                                lastWindowMoveLogTime[hwnd] = now;
                                lastWindowMovePosition[hwnd] = rect;
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore errors during debug logging
                }
            }
#endif

            // Don't trigger capture requests during restoration - the system is actively moving windows
            if (this.isRestoring)
            {
#if DEBUG
                Log.Trace("Ignoring window event during restoration (event: {0:X}, window: {1:X})", eventType, hwnd.ToInt32());
#endif
                return;
            }

            RestartDelayedCapture();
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
            if (this.ignoreCaptureRequests)
            {
                // Throttle the "Can't restart delayed capture" log messages to prevent tight loops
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

            // Log.Trace("Delayed capture timer restarted");
            this.delayedCaptureTimer.Change(DelayedCaptureTime, Timeout.Infinite);
        }

        /**
         * Under some circumstances (such as after display changes) we want to cancel any pending capture that
         * may have triggered. This is most beneficial after display change to "throw away" any captures
         * that were initiated by rogue events that happened before we are notified of the display settings change.
         */
        private void CancelDelayedCapture()
        {
            Log.Trace("Cancelling delayed capture if pending");
            this.delayedCaptureTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void BeginCaptureApplicationsOnCurrentDisplays()
        {
            if (!this.IsCaptureAllowed())
            {
                Log.Trace("Ignoring capture request... IsCaptureAllowed() returned false");
                return;
            }

            var thread = new Thread(() =>
            {
                StateDetector.WaitForWindowStabilization(() =>
                {
                    CaptureApplicationsOnCurrentDisplays();

                    //if (this.pendingCaptureRequest)
                    //{
                    //    // If we had more changes during capture, this should be set to true, so we perform a follow-up capture.
                    //    this.pendingCaptureRequest = false;
                    //    this.BeginCaptureApplicationsOnCurrentDisplays();
                    //}
                });
            })
            {
                IsBackground = true,
                Name = "PersistentWindowProcessor.BeginCaptureApplicationsOnCurrentDisplays()"
            };
            thread.Start();

        }

        private void CaptureApplicationsOnCurrentDisplays(string displayKey = null, bool initialCapture = false)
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
                    if (HasWindowChanged(displayKey, window, out curDisplayMetrics))
                    {
                        updateApps.Add(curDisplayMetrics);
                        string log = string.Format("Captured {0,-8} at ({1}, {2}) of size {3} x {4} V:{5} {6} ",
                            curDisplayMetrics,
                            curDisplayMetrics.ScreenPosition.Left,
                            curDisplayMetrics.ScreenPosition.Top,
                            curDisplayMetrics.ScreenPosition.Width,
                            curDisplayMetrics.ScreenPosition.Height,
                            window.Visible,
                            window.Title
                            );
                        string log2 = string.Format("\n    WindowPlacement.NormalPosition at ({0}, {1}) of size {2} x {3}",
                            curDisplayMetrics.WindowPlacement.NormalPosition.Left,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Top,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Width,
                            curDisplayMetrics.WindowPlacement.NormalPosition.Height
                            );
                        updateLogs.Add(log + log2);
                    }
                }

                Log.Trace("{0}Capturing windows for display setting {1}", initialCapture ? "Initial " : "", displayKey);

                List<string> commitUpdateLog = new List<string>();
                //for (int i = 0; i < maxUpdateCnt; i++)
                for (int i = 0; i < updateApps.Count; i++)
                {
                    ApplicationDisplayMetrics curDisplayMetrics = updateApps[i];
                    commitUpdateLog.Add(updateLogs[i]);
                    if (!monitorApplications[displayKey].ContainsKey(curDisplayMetrics.Key))
                    {
                        monitorApplications[displayKey].Add(curDisplayMetrics.Key, curDisplayMetrics);
                    }
                    else
                    {
                        /*
                        // partially update Normal position part of WindowPlacement
                        WindowPlacement wp = monitorApplications[displayKey][curDisplayMetrics.Key].WindowPlacement;
                        wp.NormalPosition = curDisplayMetrics.WindowPlacement.NormalPosition;
                        monitorApplications[displayKey][curDisplayMetrics.Key].WindowPlacement = wp;
                        */
                        monitorApplications[displayKey][curDisplayMetrics.Key].WindowPlacement = curDisplayMetrics.WindowPlacement;
                        monitorApplications[displayKey][curDisplayMetrics.Key].ScreenPosition = curDisplayMetrics.ScreenPosition;
                    }
                }

                //commitUpdateLog.Sort();
                Log.Trace("{0}{1}{2} windows captured", string.Join(Environment.NewLine, commitUpdateLog), Environment.NewLine, commitUpdateLog.Count);
            }
        }

        private bool HasWindowChanged(string displayKey, SystemWindow window, out ApplicationDisplayMetrics curDisplayMetrics)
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

            bool needUpdate = false;
            if (!monitorApplications[displayKey].ContainsKey(curDisplayMetrics.Key))
            {
                needUpdate = true;
            }
            else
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
            if (this.isRestoring) 
            {
                Log.Trace("Restoration already in progress, skipping duplicate request");
                return;
            }
            
            this.isRestoring = true;
            Log.Trace("Starting restoration process, setting ignoreCaptureRequests=true");
            this.ignoreCaptureRequests = true;

            var thread = new Thread(() => 
            {
                try
                {
                    Log.Trace("Restoration thread started, beginning restoration directly (no additional stabilization)");
                    // Don't call StateDetector.WaitForWindowStabilization again - we're already stable!
                    RestoreApplicationsOnCurrentDisplays();
                    Log.Trace("Restoration completed successfully");
                }
                catch (Exception ex)
                {
                    Log.Error("Error during window restoration: {0}", ex.ToString());
                }
                finally
                {
                    // Always ensure we reset these flags, even if restoration fails
                    Log.Trace("Restoration cleanup: resetting flags");
                    this.isRestoring = false;
                    this.ignoreCaptureRequests = false;
                    Log.Info("Restoration process completed, capture requests re-enabled");
                    
                    // Schedule a capture after restoration to learn the new layout
                    RestartDelayedCapture();
                }

            });
            thread.IsBackground = true;
            thread.Name = "PersistentWindowProcessor.RestoreApplicationsOnCurrentDisplays()";
            thread.Start();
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
                foreach (var window in WindowHelper.CaptureWindowsOfInterest())
                {
                    var procName = window.Process.ProcessName;
                    if (procName.Contains("CodeSetup")) // SFA: What's this about??? seems almost too specific!
                    {
                        // prevent hang in SetWindowPlacement()
                        continue;
                    }

                    var applicationKey = ApplicationDisplayMetrics.GetKey(window.HWnd, window.Process.ProcessName);

                    if (monitorApplications[matchingDisplayKey].ContainsKey(applicationKey))
                    {
                        var prevDisplayMetrics = monitorApplications[matchingDisplayKey][applicationKey];
                        var windowPlacement = prevDisplayMetrics.WindowPlacement;

                        ApplicationDisplayMetrics curDisplayMetrics = null;
                        if (!HasWindowChanged(matchingDisplayKey, window, out curDisplayMetrics))
                        {
                            continue;
                        }

                        // SetWindowPlacement will "place" the window on the correct screen based on its normal position.
                        // If the state isn't "normal/restored" the window will appear not to actually move. To solve this
                        // either a quick switch from 'restore' to whatever the target state is, or using another API
                        // to position the window.
                        bool success;
                        if (windowPlacement.ShowCmd != ShowWindowCommands.Normal)
                        {
                            var prevCmd = windowPlacement.ShowCmd;
                            windowPlacement.ShowCmd = ShowWindowCommands.Normal;
                            success = CheckWin32Error(User32.SetWindowPlacement(window.HWnd, ref windowPlacement));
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
                        success = CheckWin32Error(User32.SetWindowPlacement(window.HWnd, ref windowPlacement));

                        Log.Trace("SetWindowPlacement({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                            window.Process.ProcessName,
                            windowPlacement.NormalPosition.Left,
                            windowPlacement.NormalPosition.Top,
                            windowPlacement.NormalPosition.Width,
                            windowPlacement.NormalPosition.Height,
                            success);
                        
                        // For any windows not maximized or minimized, they might be snapped. This will place them back in their current snapped positions.
                        // (Remember: NormalPosition is used when the user wants to *restore* from the snapped position when dragging)
                        if (windowPlacement.ShowCmd != ShowWindowCommands.ShowMinimized &&
                            windowPlacement.ShowCmd != ShowWindowCommands.ShowMaximized)
                        {
                            var rect = prevDisplayMetrics.ScreenPosition;
                            success = User32.SetWindowPos(
                                window.HWnd,
                                IntPtr.Zero,
                                rect.Left,
                                rect.Top,
                                rect.Width,
                                rect.Height,
                                (uint)(SetWindowPosFlags.IgnoreZOrder
                                       | SetWindowPosFlags.AsynchronousWindowPosition));

                            Log.Trace("Restoring position of non maximized/minimized window: SetWindowPos({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                window.Process.ProcessName,
                                rect.Left,
                                rect.Top,
                                rect.Width,
                                rect.Height,
                                success);
                            CheckWin32Error(success);
                        }
                    }
                }
                Log.Trace("Restored windows position for display setting {0}", displayKey);
            }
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
