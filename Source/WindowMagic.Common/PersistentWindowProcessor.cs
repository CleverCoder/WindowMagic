using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Models;
using WindowMagic.Common.WinApiBridge;
using Timer = System.Threading.Timer;

namespace WindowMagic.Common
{
    /// <summary>
    /// Tracks window location changes to filter out noise and detect meaningful movements
    /// </summary>
    internal class WindowLocationTracker
    {
        public IntPtr LastMonitor { get; set; }
        public RECT LastBounds { get; set; }
        public DateTime LastChangeTime { get; set; }
        public int ChangeCount { get; set; }

        public bool HasMonitorChanged(IntPtr currentMonitor)
        {
            return LastMonitor != IntPtr.Zero && LastMonitor != currentMonitor;
        }

        public bool HasSignificantBoundsChange(RECT currentBounds, int threshold = 50)
        {
            return Math.Abs(currentBounds.Left - LastBounds.Left) > threshold ||
                   Math.Abs(currentBounds.Top - LastBounds.Top) > threshold ||
                   Math.Abs(currentBounds.Width - LastBounds.Width) > threshold ||
                   Math.Abs(currentBounds.Height - LastBounds.Height) > threshold;
        }

        public void Update(IntPtr monitor, RECT bounds)
        {
            LastMonitor = monitor;
            LastBounds = bounds;
            LastChangeTime = DateTime.Now;
            ChangeCount++;
        }
    }

    public class PersistentWindowProcessor : IDisposable
    {
        #region Constants
        private const int DelayedCaptureTimeMs = 3000;
        private const int DisplayChangeStabilizationMs = 15000;
        private const int ResumeSequenceDelayMs = 12000;
        private const int MinDisplayChangeWaitMs = 15000;
        private const int IgnoreCaptureLogThrottleMs = 1000;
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
        private DateTime startupTime = DateTime.MinValue;
        private readonly CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();

        // Smart filtering for EVENT_OBJECT_LOCATIONCHANGE
        private readonly Dictionary<IntPtr, WindowLocationTracker> windowLocationTrackers = new Dictionary<IntPtr, WindowLocationTracker>();
        private readonly Dictionary<IntPtr, System.Threading.Timer> locationChangeTimers = new Dictionary<IntPtr, System.Threading.Timer>();
        private const int LocationChangeDebounceMs = 500; // Wait 500ms after location changes before capturing

        // Enhanced display change monitoring (implementing all 5 phases)
        private DisplayChangeMonitor displayChangeMonitor;

        // Throttling for log messages
        private DateTime lastIgnoreCaptureLogTime = DateTime.MinValue;
        private int ignoreCaptureLogCount = 0;

        // Timers
        private System.Threading.Timer delayedCaptureTimer;
        #endregion

        public PersistentWindowProcessor()
        {
            monitorApplications = new Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>>();
            CreateEventHandlers();
            winEventsCaptureDelegate = WinEventProc;

            delayedCaptureTimer = new System.Threading.Timer(state =>
            {
                Log.Write("Delayed capture timer triggered");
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
                Log.Write("🔄 MONITOR RECONFIGURATION STARTED - Display settings changing handler invoked");
                isDisplayChanging = true;
                lastDisplayChange = DateTime.Now;
                ignoreCaptureRequests = true;
                CancelDelayedCapture();
            };

            displaySettingsChangedHandler = async (s, e) =>
            {
                try
                {
                    Log.Write("📊 MONITOR RECONFIGURATION - Display settings changed, beginning enhanced stabilization");
                    lastDisplayChange = DateTime.Now;

                    // Enhanced stabilization: Check both window stillness AND display subsystem readiness
                    await WaitForDisplaySubsystemReady(cancellationTokenSource.Token);
                    await StateDetector.WaitForWindowStabilizationAsync(cancellationToken: cancellationTokenSource.Token);

                    BeginRestoreApplicationsOnCurrentDisplays();

                    // Reset display changing flag after stabilization period
                    var resetTimer = new Timer(state =>
                    {
                        Log.Write("✅ MONITOR RECONFIGURATION COMPLETED - Display change sequence considered complete, re-enabling normal capture timing");
                        isDisplayChanging = false;
                    }, null, DisplayChangeStabilizationMs, Timeout.Infinite);
                }
                catch (Exception ex)
                {
                    Log.Write("❌ Error in display settings changed handler: {0}", ex.Message);
                }
            };

            powerModeChangedHandler = (s, e) =>
            {
                switch (e.Mode)
                {
                    case PowerModes.Suspend:
                        Log.Write("System Suspending");
                        break;

                    case PowerModes.Resume:
                        Log.Write("System Resuming");
                        isDisplayChanging = true;
                        lastDisplayChange = DateTime.Now;
                        ignoreCaptureRequests = true;
                        CancelDelayedCapture();
                        BeginRestoreApplicationsOnCurrentDisplays();

                        var resetTimer = new Timer(state =>
                        {
                            Log.Write("Resume sequence considered complete, re-enabling normal capture timing");
                            isDisplayChanging = false;
                        }, null, ResumeSequenceDelayMs, Timeout.Infinite);
                        break;

                    default:
                        Log.Write("Unhandled power mode change: {0}", e.Mode);
                        break;
                }
            };

            sessionSwitchEventHandler = (sender, args) =>
            {
                if (args.Reason == SessionSwitchReason.SessionLock)
                {
                    Log.Write("Session locked");
                    isSessionLocked = true;
                }
                else if (args.Reason == SessionSwitchReason.SessionUnlock)
                {
                    Log.Write("Session unlocked");
                    isSessionLocked = false;
                }
            };
        }

        public void Start()
        {
            Log.Write("🚀 PersistentWindowProcessor.Start() called");
            
            // Set startup stabilization period to prevent multiple captures during app initialization
            startupTime = DateTime.Now;
            const int STARTUP_STABILIZATION_MS = 3000; // 3 seconds
            
            try
            {
                Log.Write("🚀 Performing initial window layout capture...");
                CaptureApplicationsOnCurrentDisplays(initialCapture: true);
                Log.Write("🚀 Initial capture completed");
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ Initial display capture failed: {0}", ex);
                // keep running – app can still function without initial layout
            }

            Log.Write("Attaching event handlers");

            // Initialize the comprehensive 5-phase DisplayChangeMonitor
            displayChangeMonitor = new DisplayChangeMonitor();
            displayChangeMonitor.DisplayChangeStarted += OnDisplayChangeStarted;
            displayChangeMonitor.DisplayStabilizationCompleted += OnDisplayStabilizationCompleted;

            // Keep legacy SystemEvents for compatibility, but primary detection is now via DisplayChangeMonitor
            SystemEvents.DisplaySettingsChanging += displaySettingsChangingHandler;
            SystemEvents.DisplaySettingsChanged += displaySettingsChangedHandler;
            SystemEvents.PowerModeChanged += powerModeChangedHandler;
            SystemEvents.SessionSwitch += sessionSwitchEventHandler;

            AttachWindowEventHooks();
            
            Log.Write("🚀 Startup completed, enabling event processing in {0}ms", STARTUP_STABILIZATION_MS);
        }

        private void OnDisplayChangeStarted()
        {
            Log.Write("🔄 5-PHASE MONITOR - Display change started, enabling comprehensive stabilization");
            isDisplayChanging = true;
            lastDisplayChange = DateTime.Now;
            ignoreCaptureRequests = true;
            CancelDelayedCapture();
        }

        private void OnDisplayStabilizationCompleted(bool timedOut)
        {
            Log.Write("🏁 5-PHASE MONITOR - Stabilization completed (timeout: {0}), beginning restoration", timedOut);

            // Proceed with restoration regardless of timeout to prevent hanging
            BeginRestoreApplicationsOnCurrentDisplays();

            // Reset display changing flag after stabilization period
            var resetTimer = new Timer(state =>
            {
                Log.Write("✅ MONITOR RECONFIGURATION COMPLETED - 5-phase sequence complete, re-enabling normal capture timing");
                isDisplayChanging = false;
            }, null, DisplayChangeStabilizationMs, Timeout.Infinite);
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

            // Window minimization events
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_SYSTEM_MINIMIZESTART,
                (uint)User32Events.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero,
                winEventsCaptureDelegate,
                0, 0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            // RE-ENABLED: EVENT_OBJECT_LOCATIONCHANGE with smart filtering
            // This catches Windows+Shift+Arrow movements that MOVESIZEEND misses
            winEventHookHandles.Add(User32.SetWinEventHook(
                (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE,
                (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                winEventsCaptureDelegate,
                0, 0,
                (uint)User32Events.WINEVENT_OUTOFCONTEXT));

            Log.Write("Attached window event hooks including EVENT_OBJECT_LOCATIONCHANGE for Win+Shift+Arrow detection");
        }

        private bool IsCaptureAllowed()
        {
            // Don't capture during session lock, restoration, or when explicitly ignoring
            if (isSessionLocked || ignoreCaptureRequests || isRestoring)
                return false;

            // Prevent captures during startup stabilization period (first 3 seconds)
            if (startupTime != DateTime.MinValue)
            {
                var timeSinceStartup = DateTime.Now - startupTime;
                const int STARTUP_STABILIZATION_MS = 3000;
                
                if (timeSinceStartup.TotalMilliseconds < STARTUP_STABILIZATION_MS)
                {
                    // Only log occasionally to avoid spam
                    var timeSinceLastLog = DateTime.Now - lastIgnoreCaptureLogTime;
                    if (timeSinceLastLog.TotalSeconds > 1)
                    {
                        Log.Write("🚀 Ignoring capture during startup stabilization period ({0}ms remaining)", 
                            STARTUP_STABILIZATION_MS - (int)timeSinceStartup.TotalMilliseconds);
                        lastIgnoreCaptureLogTime = DateTime.Now;
                    }
                    return false;
                }
            }

            // During display changes, be extra cautious about capturing too soon
            if (isDisplayChanging)
            {
                var timeSinceDisplayChange = DateTime.Now - lastDisplayChange;

                if (timeSinceDisplayChange.TotalMilliseconds < MinDisplayChangeWaitMs)
                {
                    Log.Write("Delaying capture - only {0}ms since display change (need {1}ms)",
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
            Log.Write("=== MANUAL CAPTURE REQUESTED ===");

            LogCurrentState();

            lock (displayChangeLock)
            {
                // Force immediate capture of all windows without waiting for stabilization
                CaptureApplicationsOnCurrentDisplays(initialCapture: false, forceCapture: true);
            }

            Log.Write("=== MANUAL CAPTURE COMPLETED ===");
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

                Log.Write("=== Saved Layouts Summary ===");
                Log.Write("Total saved display configurations: {0}", monitorApplications.Count);
                foreach (var config in monitorApplications)
                {
                    Log.Write("Config '{0}': {1} windows", config.Key, config.Value.Count);
                }
                Log.Write("============================");
            }
            catch (Exception ex)
            {
                Log.Write("Error logging current state: {0}", ex.ToString());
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
            // Don't process ANY individual window events during restoration or when ignoring capture requests
            if (isRestoring || ignoreCaptureRequests)
            {
                // During monitor reconfigurations, completely ignore individual window events
                // to prevent interference with the stabilization and restoration process
                return;
            }

            // For individual window events, only capture that specific window
            // Don't trigger full system captures - those are only for monitor reconfigurations
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    var window = new SystemWindow(hwnd);
                    if (IsWindowOfInterest(window))
                    {
                        string eventTypeName = GetEventTypeName(eventType);
                        
                        // Smart filtering for EVENT_OBJECT_LOCATIONCHANGE
                        if (eventType == (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE)
                        {
                            if (ShouldProcessLocationChange(window, hwnd))
                            {
                                Log.Write("🎯 Filtered location change for {0}: {1} (monitor changed or significant movement)", eventTypeName, window.Title);
                                ScheduleDelayedLocationCapture(window, hwnd);
                            }
                            // Note: We don't log when we ignore location changes to avoid spam
                        }
                        else
                        {
                            // For other events (MOVESIZEEND, FOREGROUND, etc.), process immediately
                            Log.Write("Individual window capture triggered by {0}: {1}", eventTypeName, window.Title);
                            CaptureIndividualWindow(window);
                        }
                    }
                }
                catch (Exception ex)
                {
                    string eventTypeName = GetEventTypeName(eventType);
                    Log.Write("Error capturing individual window on {0}: {1}", eventTypeName, ex.Message);
                }
            }
        }

        /// <summary>
        /// Converts event type code to readable name for debugging
        /// </summary>
        private string GetEventTypeName(uint eventType)
        {
            return eventType switch
            {
                (uint)User32Events.EVENT_SYSTEM_MOVESIZEEND => "MOVE/RESIZE_END",
                (uint)User32Events.EVENT_SYSTEM_FOREGROUND => "FOREGROUND_CHANGE",
                (uint)User32Events.EVENT_SYSTEM_MINIMIZESTART => "MINIMIZE_START",
                (uint)User32Events.EVENT_SYSTEM_MINIMIZEEND => "MINIMIZE_END",
                (uint)User32Events.EVENT_OBJECT_LOCATIONCHANGE => "LOCATION_CHANGE",
                _ => $"UNKNOWN_EVENT_0x{eventType:X8}"
            };
        }

        /// <summary>
        /// Captures a single window that has changed, rather than scanning all windows.
        /// This is used for individual window movements/changes, not monitor reconfigurations.
        /// </summary>
        private void CaptureIndividualWindow(SystemWindow window)
        {
            if (!IsCaptureAllowed())
            {
                return;
            }

            lock (displayChangeLock)
            {
                var metrics = DesktopDisplayMetrics.Capture();
                var displayKey = metrics.Key;

                if (!monitorApplications.ContainsKey(displayKey))
                {
                    monitorApplications.Add(displayKey, new SortedDictionary<string, ApplicationDisplayMetrics>());
                }

                try
                {
                    ApplicationDisplayMetrics curDisplayMetrics = null;
                    bool shouldCapture = HasWindowChanged(displayKey, window, out curDisplayMetrics, false);

                    if (shouldCapture && curDisplayMetrics != null)
                    {
                        monitorApplications[displayKey][curDisplayMetrics.Key] = curDisplayMetrics;

                        Log.Write("Updated window: {0} at ({1}, {2}) size {3}x{4}",
                            curDisplayMetrics.ApplicationName,
                            curDisplayMetrics.ScreenPosition.Left,
                            curDisplayMetrics.ScreenPosition.Top,
                            curDisplayMetrics.ScreenPosition.Width,
                            curDisplayMetrics.ScreenPosition.Height);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Error updating individual window {0}: {1}", window.Title, ex.Message);
                }
            }
        }

        /// <summary>
        /// Determines if a window is worth tracking for position management.
        /// </summary>
        private bool IsWindowOfInterest(SystemWindow window)
        {
            try
            {
                // Basic validity checks
                if (window?.HWnd == IntPtr.Zero || !window.Visible || !window.IsEnabled)
                    return false;

                // Exclude child windows, tool windows, no-activate windows
                if (window.IsChildWindow || window.IsToolWindow || window.IsNoActivate)
                    return false;

                // Must have taskbar button (main application windows)
                if (!window.HasTaskbarButton)
                    return false;

                // Check if minimized and log it - include them for restoration purposes
                var windowPlacement = new WindowPlacement();
                User32.GetWindowPlacement(window.HWnd, ref windowPlacement);

                if (windowPlacement.ShowCmd == ShowWindowCommands.ShowMinimized)
                {
                    Log.Write($"DEBUG: Including minimized window '{window.Title}' - will use WindowPlacement.NormalPosition for restoration");
                }

                // Exclude cloaked windows (UWP containers, system hidden windows)
                if (IsWindowCloaked(window.HWnd))
                    return false;

                // Exclude known system window classes
                var className = window.ClassName;
                if (className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                    className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                    className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                    return false;

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if a window is cloaked (hidden by DWM).
        /// </summary>
        private bool IsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                var result = DwmApi.DwmGetWindowAttribute(
                    hwnd,
                    (int)DwmApi.DWMWINDOWATTRIBUTE.DWMWA_CLOAKED,
                    out IntPtr cloakedValue,
                    sizeof(int));

                if (result != 0)
                    return false;

                var cloakedReason = (DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON)cloakedValue.ToInt32();
                return cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_APP) ||
                       cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_INHERITED) ||
                       cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_SHELL);
            }
            catch
            {
                return false;
            }
        }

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
                        Log.Write("🚫 CAPTURE BLOCKED - Monitor reconfiguration in progress, ignoring capture requests. (suppressed {0} similar messages)", ignoreCaptureLogCount);
                        ignoreCaptureLogCount = 0;
                    }
                    else
                    {
                        Log.Write("🚫 CAPTURE BLOCKED - Monitor reconfiguration in progress, ignoring capture requests.");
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

            Log.Write("Window change detected - scheduling capture in {0}ms after stability is reached", DelayedCaptureTimeMs);
            delayedCaptureTimer.Change(DelayedCaptureTimeMs, Timeout.Infinite);
        }

        /**
         * Under some circumstances (such as after display changes) we want to cancel any pending capture that
         * may have triggered. This is most beneficial after display change to "throw away" any captures
         * that were initiated by rogue events that happened before we are notified of the display settings change.
         */
        private void CancelDelayedCapture()
        {
            Log.Write("Cancelling delayed capture if pending");
            delayedCaptureTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void BeginCaptureApplicationsOnCurrentDisplays()
        {
            if (!IsCaptureAllowed())
            {
                Log.Write("Ignoring capture request... IsCaptureAllowed() returned false");
                return;
            }

            try
            {
                // Skip stabilization check for normal window movements - only stabilize during display changes
                Log.Write("Normal window movement detected - capturing immediately without stabilization check");
                CaptureApplicationsOnCurrentDisplays();
            }
            catch (Exception ex)
            {
                Log.Write("Error during window capture: {0}", ex.Message);
            }
        }

        private void CaptureApplicationsOnCurrentDisplays(string displayKey = null, bool initialCapture = false, bool forceCapture = false)
        {
            lock(displayChangeLock)
            {
                if (displayKey == null)
                {
                    DesktopDisplayMetrics metrics = DesktopDisplayMetrics.Capture();
                    displayKey = metrics.Key;
                }

                if (!monitorApplications.ContainsKey(displayKey))
                {
                    monitorApplications.Add(displayKey, new SortedDictionary<string, ApplicationDisplayMetrics>());
                }

                List<string> updateLogs = new List<string>();
                List<ApplicationDisplayMetrics> updateApps = new List<ApplicationDisplayMetrics>();
                var appWindows =  WindowHelper.CaptureWindowsOfInterest();

                // Debug: Log how many windows we found
                Log.Write("Found {0} windows of interest to evaluate", appWindows.Count());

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

                Log.Write("{0}{1}Capturing windows for display setting {2}",
                    initialCapture ? "Initial " : "",
                    forceCapture ? "Force " : "",
                    displayKey);

                if (updateApps.Count > 0)
                {
                    // Log captured windows in a clean format
                    foreach (string logEntry in updateLogs)
                    {
                        Log.Write(logEntry);
                    }
                    Log.Write("{0} windows captured", updateApps.Count);
                }
                else
                {
                    Log.Write("No window changes detected");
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
                Log.Write("Window {0} ({1}) is new, will capture", window.Title, curDisplayMetrics.Key);
                needUpdate = true;
            }
            else if (!needUpdate)
            {
                ApplicationDisplayMetrics prevDisplayMetrics = monitorApplications[displayKey][curDisplayMetrics.Key];
                if (prevDisplayMetrics.ProcessId != curDisplayMetrics.ProcessId)
                {
                    // key collision between dead window and new window with the same hwnd
                    Log.Write("Window {0} ({1}) process ID changed, will capture", window.Title, curDisplayMetrics.Key);
                    monitorApplications[displayKey].Remove(curDisplayMetrics.Key);
                    needUpdate = true;
                }
                else if (!prevDisplayMetrics.ScreenPosition.Equals(curDisplayMetrics.ScreenPosition))
                {
                    Log.Write("Window {0} ({1}) position changed, will capture", window.Title, curDisplayMetrics.Key);
                    needUpdate = true;

                    Log.Write("Window position changed for: {0} {1} {2}.",
                        window.Process.ProcessName, processId, window.HWnd.ToString("X8"));
                }
                else if (!prevDisplayMetrics.EqualPlacement(curDisplayMetrics))
                {
                    needUpdate = true;

                    Log.Write("Window placement changed for: {0} {1} {2}.",
                        window.Process.ProcessName, processId, window.HWnd.ToString("X8"));
                }
            }

            return needUpdate;
        }

        private async void BeginRestoreApplicationsOnCurrentDisplays()
        {
            if (isRestoring)
            {
                Log.Write("Restoration already in progress, skipping duplicate request");
                return;
            }

            isRestoring = true;
            Log.Write("Starting restoration process, setting ignoreCaptureRequests=true");
            ignoreCaptureRequests = true;

            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        Log.Write("Restoration task started, beginning restoration directly (no additional stabilization)");
                        RestoreApplicationsOnCurrentDisplays();
                        Log.Write("Restoration completed successfully");
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Error during window restoration: {0}", ex.ToString());
                    }
                }, cancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                Log.Write("Window restoration was cancelled");
            }
            finally
            {
                ResetRestorationState();
            }
        }

        private void ResetRestorationState()
        {
            Log.Write("Restoration cleanup: resetting flags");
            isRestoring = false;

            // Wait a moment before re-enabling captures to let the restoration settle
            Log.Write("✅ RESTORATION COMPLETED - Waiting before re-enabling capture requests");

            // Re-enable capture requests after restoration
            ignoreCaptureRequests = false;
            Log.Write("✅ CAPTURE RE-ENABLED - Restoration process completed, capture requests re-enabled");

            // Don't schedule immediate capture during display changes - let the timer handle it
            if (!isDisplayChanging)
            {
                Log.Write("Scheduling normal post-restoration capture in {0}ms", DelayedCaptureTimeMs);
                delayedCaptureTimer.Change(DelayedCaptureTimeMs, Timeout.Infinite);
            }
            else
            {
                Log.Write("Skipping post-restoration capture - display change still in progress");
                var timeSinceDisplayChange = DateTime.Now - lastDisplayChange;
                Log.Write("Time since last display change: {0}ms", timeSinceDisplayChange.TotalMilliseconds);
            }
        }

        private void RestoreApplicationsOnCurrentDisplays(string displayKey = null)
        {
            try
            {
                lock (displayChangeLock)
                {
                    try
                    {
                        if (displayKey == null)
                        {
                            DesktopDisplayMetrics metrics = DesktopDisplayMetrics.Capture();
                            displayKey = metrics.Key;
                        }

                        string matchingDisplayKey = displayKey;

                        if (!monitorApplications.ContainsKey(displayKey)
                            || monitorApplications[displayKey].Count == 0)
                        {
                            // Try to find a similar display configuration (for A/B switch tolerance)
                            DesktopDisplayMetrics currentMetrics = DesktopDisplayMetrics.Capture();
                            matchingDisplayKey = DiagnosticHelper.FindSimilarDisplayConfiguration(monitorApplications, currentMetrics);

                            if (matchingDisplayKey == null)
                            {
                                Log.Write("Unknown display configuration {0} and no similar configuration found", displayKey);
                                return;
                            }
                            else
                            {
                                Log.Write("Using similar display configuration {0} for restoration (current: {1})", matchingDisplayKey, displayKey);
                            }
                        }

                        Log.Write("Restoring applications for {0}", matchingDisplayKey);
                        Log.Write("Available saved windows: {0}", monitorApplications[matchingDisplayKey].Count);
                        foreach (var savedWindow in monitorApplications[matchingDisplayKey].Take(5))
                        {
                            Log.Write("  Saved window key: {0}", savedWindow.Key);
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
                    Log.Write("Checking current window key: {0} (Process: {1})", applicationKey, procName);

                    if (monitorApplications[matchingDisplayKey].ContainsKey(applicationKey))
                    {
                        matchedWindowCount++;
                        Log.Write("Found matching saved window for: {0}", applicationKey);
                        var prevDisplayMetrics = monitorApplications[matchingDisplayKey][applicationKey];
                        var windowPlacement = prevDisplayMetrics.WindowPlacement;

                        ApplicationDisplayMetrics curDisplayMetrics = null;
                        // For restoration, we always want to attempt to restore the window to its saved position
                        // Don't skip based on HasWindowChanged - that's for capture logic, not restoration
                        HasWindowChanged(matchingDisplayKey, window, out curDisplayMetrics, false); // Get current metrics for comparison

                        Log.Write("Attempting to restore window: {0} from saved position [{1},{2}] to current [{3},{4}]",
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
                                success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(window.HWnd, ref windowPlacement),
                                    window.Process.ProcessName, "SetWindowPlacement (toggle to normal)", ref accessDeniedCount);
                                windowPlacement.ShowCmd = prevCmd;

                                Log.Write("Toggling to normal window state for: ({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                    window.Process.ProcessName,
                                    windowPlacement.NormalPosition.Left,
                                    windowPlacement.NormalPosition.Top,
                                    windowPlacement.NormalPosition.Width,
                                    windowPlacement.NormalPosition.Height,
                                    success);
                            }

                            // Set final window placement data - sets "normal" position for all windows (used for de-snapping and screen ID'ing)
                            success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(window.HWnd, ref windowPlacement),
                                window.Process.ProcessName, "SetWindowPlacement", ref accessDeniedCount);

                            Log.Write("SetWindowPlacement({0} [{1}x{2}]-[{3}x{4}]) - {5}",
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

                                Log.Write("Restoring position of non maximized/minimized window: SetWindowPos({0} [{1}x{2}]-[{3}x{4}]) - {5}",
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
                            Log.Write("Exception while restoring window for {0}: {1}", window.Process.ProcessName, ex.Message);
                            failureCount++;
                        }

                        if (!windowRestored)
                        {
                            failureCount++;
                        }
                    }
                }

                // Summary logging
                Log.Write("Restoration analysis: Found {0} current windows, {1} had saved layouts, attempting to restore {2}",
                    currentWindowCount, matchedWindowCount, matchedWindowCount);

                if (accessDeniedCount > 0)
                {
                    Log.Write("Restoration completed: {0} successful, {1} failed ({2} access denied). " +
                             "Access denied errors typically occur with elevated processes, system windows, or UWP apps.",
                        successCount, failureCount, accessDeniedCount);
                }
                else
                {
                    Log.Write("Restoration completed: {0} successful, {1} failed", successCount, failureCount);
                }

                Log.Write("Restored windows position for display setting {0}", displayKey);
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        Log.Write("🚨 CRITICAL ERROR - Array bounds exception during restoration: {0}", ex.Message);
                        Log.Write("🚨 This indicates corrupted display configuration data. Restoration aborted to prevent crash.");
                    }
                    catch (Exception ex)
                    {
                        Log.Write("🚨 CRITICAL ERROR - Unexpected exception during restoration: {0}", ex.ToString());
                        Log.Write("🚨 Restoration aborted to prevent application crash.");
                    }
                }
            }
            catch (Exception outerEx)
            {
                Log.Write("🚨 FATAL ERROR - Exception in restoration outer scope: {0}", outerEx.ToString());
                Log.Write("🚨 Application will continue running but restoration failed.");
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
                    Log.Write("Access denied when trying {0} on {1} (process may be elevated or protected)", operation, processName);
                }
                else
                {
                    Log.Write("Failed {0} on {1}: {2} (Error code: {3})", operation, processName, error, lastError);
                }
            }

            return success;
        }

        private static bool CheckWin32Error(bool success)
        {
            if (!success)
            {
                string error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                Log.Write(error);
            }

            return success;
        }

        /// <summary>
        /// Waits for the display subsystem to be ready before attempting restoration.
        /// This addresses the issue where restoration happens before taskbars appear.
        /// </summary>
        private async Task WaitForDisplaySubsystemReady(CancellationToken cancellationToken)
        {
            Log.Write("🔍 DISPLAY SUBSYSTEM CHECK - Verifying display subsystem readiness...");

            var displays = Display.GetDisplays();
            if (displays.Count <= 1)
            {
                Log.Write("✅ DISPLAY SUBSYSTEM READY - Single monitor setup, no additional checks needed");
                return; // Single monitor is always ready quickly
            }

            // For multi-monitor setups, wait a bit for the display subsystem to initialize
            Log.Write("⏳ DISPLAY SUBSYSTEM WAIT - Multi-monitor setup detected ({0} displays), waiting for subsystem initialization", displays.Count);

            try
            {
                // Wait for display subsystem to stabilize (this is where taskbars get created)
                await Task.Delay(2000, cancellationToken);

                // Verify DWM is responsive
                try
                {
                    var result = DwmApi.DwmFlush();
                    if (result == 0)
                    {
                        Log.Write("✅ DISPLAY SUBSYSTEM READY - DWM responsive, subsystem appears ready");
                    }
                    else
                    {
                        Log.Write("⚠️ DISPLAY SUBSYSTEM WARNING - DWM flush returned {0}, proceeding anyway", result);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ DISPLAY SUBSYSTEM WARNING - DWM check failed: {0}, proceeding anyway", ex.Message);
                }
            }
            catch (OperationCanceledException)
            {
                Log.Write("⚠️ DISPLAY SUBSYSTEM TIMEOUT - Operation was cancelled");
                throw;
            }
        }

        #region IDisposable
        private bool isDisposed = false; // To detect redundant calls

        protected virtual void Dispose(bool disposing)
        {
            if (!isDisposed)
            {
                if (disposing)
                {
                    // Cancel any ongoing async operations
                    cancellationTokenSource.Cancel();

                    // Dispose the comprehensive DisplayChangeMonitor
                    displayChangeMonitor?.Dispose();

                    if (this.displaySettingsChangedHandler != null)
                    {
                        SystemEvents.DisplaySettingsChanged -= this.displaySettingsChangedHandler;
                    }
                    if (this.powerModeChangedHandler != null)
                    {
                        SystemEvents.PowerModeChanged -= this.powerModeChangedHandler;
                    }
                    if (this.displaySettingsChangingHandler != null)
                    {
                        SystemEvents.DisplaySettingsChanging -= this.displaySettingsChangingHandler;
                    }
                    if (this.sessionSwitchEventHandler != null)
                    {
                        SystemEvents.SessionSwitch -= this.sessionSwitchEventHandler;
                    }

                    // Dispose timers
                    delayedCaptureTimer?.Dispose();

                    // Dispose location change timers and clear trackers
                    foreach (var timer in locationChangeTimers.Values)
                    {
                        timer?.Dispose();
                    }
                    locationChangeTimers.Clear();
                    windowLocationTrackers.Clear();

                    // Dispose cancellation token source
                    cancellationTokenSource?.Dispose();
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

        /// <summary>
        /// Determines if a location change event should be processed based on smart filtering
        /// </summary>
        private bool ShouldProcessLocationChange(SystemWindow window, IntPtr hwnd)
        {
            try
            {
                // Get current window info
                var currentBounds = window.Position;
                var currentMonitor = User32.MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST

                // Get or create tracker for this window
                if (!windowLocationTrackers.TryGetValue(hwnd, out var tracker))
                {
                    tracker = new WindowLocationTracker();
                    windowLocationTrackers[hwnd] = tracker;
                }

                // Check if this is a significant change
                bool monitorChanged = tracker.HasMonitorChanged(currentMonitor);
                bool significantMove = tracker.HasSignificantBoundsChange(currentBounds, 50);

                // Update tracker
                tracker.Update(currentMonitor, currentBounds);

                // Only process if monitor changed or significant movement
                if (monitorChanged)
                {
                    Log.Write("📺 Monitor change detected for {0}", window.Title);
                    return true;
                }

                if (significantMove)
                {
                    Log.Write("📐 Significant movement detected for {0} ({1}px+ change)", window.Title, 50);
                    return true;
                }

                // Ignore small movements and noise
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("Error in location change filtering: {0}", ex.Message);
                return false; // When in doubt, don't process
            }
        }

        /// <summary>
        /// Schedules a delayed capture for location changes to debounce rapid events
        /// </summary>
        private void ScheduleDelayedLocationCapture(SystemWindow window, IntPtr hwnd)
        {
            // Cancel any existing timer for this window
            if (locationChangeTimers.TryGetValue(hwnd, out var existingTimer))
            {
                existingTimer.Dispose();
            }

            // Create new debounced timer
            var timer = new System.Threading.Timer(state =>
            {
                try
                {
                    Log.Write("⏰ Delayed location capture executing for {0}", window.Title);
                    CaptureIndividualWindow(window);
                    
                    // Clean up
                    if (locationChangeTimers.TryGetValue(hwnd, out var timerToRemove))
                    {
                        timerToRemove.Dispose();
                        locationChangeTimers.Remove(hwnd);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Error in delayed location capture: {0}", ex.Message);
                }
            }, null, LocationChangeDebounceMs, Timeout.Infinite);

            locationChangeTimers[hwnd] = timer;
        }

        /// <summary>
        /// Safe wrapper for SetWindowPlacement that ensures the Length field is properly set
        /// to prevent access violation crashes (0xC0000005)
        /// </summary>
        private static bool SafeSetWindowPlacement(IntPtr hWnd, ref WindowPlacement wp)
        {
            if (!User32.IsWindow(hWnd)) return false;

            wp.Length = Marshal.SizeOf<WindowPlacement>();   // ★ ALWAYS set length
            return User32.SetWindowPlacement(hWnd, ref wp);
        }

    }

}
