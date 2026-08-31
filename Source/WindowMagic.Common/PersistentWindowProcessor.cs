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
    private const int DelayedCaptureTimeMs = 3000; // Debounce for normal move sequences
    private const int DisplayChangeStabilizationMs = 8000; // Shorter window for re-enable of normal capture after restore
    private const int ResumeSequenceDelayMs = 8000; // Power resume alignment with new stabilization target
    private const int MinDisplayChangeWaitMs = 2500; // Allow earlier capture vs previous 15s blanket
    private const int IgnoreCaptureLogThrottleMs = 1000;
	private const int PostRestoreForceCaptureDelayMs = 2000; // Extra delay after stabilization before force-saving layout
    private const int PostRestoreRecaptureDeferralMs = 10000; // Suppress saving system-driven moves this long (unless user input ends it early)
    private const int SuppressCaptureUserInputResumeMs = 1500; // Need this much idle (no input) to end suppression early once user interaction detected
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
    private DateTime restorationStartTime = DateTime.MinValue;
    private DateTime postRestoreSuppressionStart = DateTime.MinValue;
    private bool suppressingSystemRepositions = false;
        // Process-lifetime token. Cancelled only on Dispose - never by "Cancel Restoration",
        // otherwise a single user cancellation would permanently disable every future
        // restoration and stabilization wait for the rest of the process lifetime.
        private readonly CancellationTokenSource shutdownTokenSource = new CancellationTokenSource();

        // Per-restoration token, linked to the shutdown token. Recreated for each restoration
        // so cancelling one restoration has no effect on the next.
        private CancellationTokenSource restorationTokenSource;

    // Restoration lifecycle events for UI (systray) feedback
    public event Action RestorationStarted;
    public event Action RestorationCompleted;
    public event Action RestorationCancelled;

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
    private System.Threading.Timer postStabilizationForceCaptureTimer;
    // Held in a field so the GC can't collect the timer before it fires. A Timer assigned only
    // to a local goes out of scope immediately and is eligible for collection, which used to
    // mean isDisplayChanging could stay true indefinitely and block all captures.
    private System.Threading.Timer displayChangeResetTimer;
    private System.Threading.Timer driftCorrectionTimer; // Re-verifies a few seconds after restore
    private int driftCorrectionPassesRemaining = 0;
    private Dictionary<IntPtr, ApplicationDisplayMetrics> lastRestorationExpectedPlacements = new Dictionary<IntPtr, ApplicationDisplayMetrics>();
        #endregion

        public PersistentWindowProcessor()
        {
            monitorApplications = new Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>>();
            CreateEventHandlers();
            winEventsCaptureDelegate = WinEventProc;

            delayedCaptureTimer = new System.Threading.Timer(state =>
            {
                Log.Debug("Delayed capture timer triggered");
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
                Log.Info("🔄 MONITOR RECONFIGURATION STARTED - Display settings changing handler invoked");

                // This is the ONLY event that genuinely fires before the mode change, so it is the
                // only place a real "pre-change snapshot" can be taken. Capture first, while the
                // outgoing display key and the window positions are both still valid.
                try
                {
                    Log.Info("📸 PRE-CHANGE SNAPSHOT - Capturing layout while the outgoing configuration is still active");
                    ForceCaptureLayout();
                }
                catch (Exception ex)
                {
                    Log.Info("⚠️ Error during pre-change force capture: {0}", ex.Message);
                }

                isDisplayChanging = true;
                lastDisplayChange = DateTime.Now;
                ignoreCaptureRequests = true;
                CancelDelayedCapture();
                // Invalidate cached stable display key so next capture reflects the new config immediately
                DesktopDisplayMetrics.InvalidateCache();
            };

            displaySettingsChangedHandler = async (s, e) =>
            {
                try
                {
                    Log.Info("📊 MONITOR RECONFIGURATION - Display settings changed, beginning enhanced stabilization");
                    lastDisplayChange = DateTime.Now;
                    // Ensure subsequent captures/restarts rebuild the stable key after change
                    DesktopDisplayMetrics.InvalidateCache();

                    // Enhanced stabilization: Check both window stillness AND display subsystem readiness
                    await WaitForDisplaySubsystemReady(shutdownTokenSource.Token);
                    await StateDetector.WaitForWindowStabilizationAsync(cancellationToken: shutdownTokenSource.Token);

                    BeginRestoreApplicationsOnCurrentDisplays();

                    // Reset display changing flag after stabilization period
                    displayChangeResetTimer?.Dispose();
                    displayChangeResetTimer = new Timer(state =>
                    {
                        Log.Info("✅ MONITOR RECONFIGURATION COMPLETED - Display change sequence considered complete, re-enabling normal capture timing");
                        isDisplayChanging = false;
                    }, null, DisplayChangeStabilizationMs, Timeout.Infinite);

                    // After stabilization completes, force-save the current layout so it's available for the next switch
                    postStabilizationForceCaptureTimer?.Dispose();
                    postStabilizationForceCaptureTimer = new Timer(state =>
                    {
                        try
                        {
                            Log.Info("🧷 POST-STABILIZATION - Forcing a full layout capture for the current configuration");
                            ForceCaptureLayout();
                        }
                        catch (Exception ex2)
                        {
                            Log.Info("⚠️ Error during post-stabilization force capture: {0}", ex2.Message);
                        }
                    }, null, DisplayChangeStabilizationMs + PostRestoreForceCaptureDelayMs, Timeout.Infinite);
                }
                catch (Exception ex)
                {
                    Log.Info("❌ Error in display settings changed handler: {0}", ex.Message);
                }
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

                        displayChangeResetTimer?.Dispose();
                        displayChangeResetTimer = new Timer(state =>
                        {
                            Log.Info("Resume sequence considered complete, re-enabling normal capture timing");
                            isDisplayChanging = false;
                        }, null, ResumeSequenceDelayMs, Timeout.Infinite);
                        break;

                    default:
                        Log.Debug("Unhandled power mode change: {0}", e.Mode);
                        break;
                }
            };

            sessionSwitchEventHandler = (sender, args) =>
            {
                if (args.Reason == SessionSwitchReason.SessionLock)
                {
                    Log.Info("Session locked");
                    isSessionLocked = true;
                }
                else if (args.Reason == SessionSwitchReason.SessionUnlock)
                {
                    Log.Info("Session unlocked");
                    isSessionLocked = false;
                }
            };
        }

        public void Start()
        {
            Log.Info("🚀 PersistentWindowProcessor.Start() called");
            
            // Set startup stabilization period to prevent multiple captures during app initialization
            startupTime = DateTime.Now;
            const int STARTUP_STABILIZATION_MS = 3000; // 3 seconds
            
            try
            {
                Log.Debug("🚀 Performing initial window layout capture...");
                CaptureApplicationsOnCurrentDisplays(initialCapture: true);
                Log.Debug("🚀 Initial capture completed");
            }
            catch (Exception ex)
            {
                Log.Info("⚠️ Initial display capture failed: {0}", ex);
                // keep running – app can still function without initial layout
            }

            Log.Debug("Attaching event handlers");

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
            
            Log.Info("🚀 Startup completed, enabling event processing in {0}ms", STARTUP_STABILIZATION_MS);
        }

        private void OnDisplayChangeStarted()
        {
            Log.Info("🔄 5-PHASE MONITOR - Display change started, enabling comprehensive stabilization");
            isDisplayChanging = true;
            lastDisplayChange = DateTime.Now;
            ignoreCaptureRequests = true;
            CancelDelayedCapture();
            // Force stable key regeneration during the 5-phase monitor change sequence
            DesktopDisplayMetrics.InvalidateCache();

            // NOTE: no force-capture here, deliberately.
            //
            // This handler runs off WM_DISPLAYCHANGE, which Windows sends *after* the mode change.
            // By then the monitors have already gone (or come back) and the windows have already
            // been collapsed onto the survivors. A force-capture at this point writes those
            // collapsed positions under the *incoming* display key - and when that key resolves to
            // a configuration we already have a good layout for, it overwrites that layout with the
            // collapsed one moments before we try to restore from it.
            //
            // The genuine pre-change snapshot now lives in displaySettingsChangingHandler. The
            // outgoing layout is in any case kept current by continuous event-driven capture, so
            // nothing is lost by not capturing here.
        }

        private void OnDisplayStabilizationCompleted(bool timedOut)
        {
            Log.Info("🏁 5-PHASE MONITOR - Stabilization completed (timeout: {0}), beginning restoration", timedOut);

            // Proceed with restoration regardless of timeout to prevent hanging
            BeginRestoreApplicationsOnCurrentDisplays();

            // Begin suppression of system-driven reposition noise
            StartSuppressionWindow();

            // Reset display changing flag after stabilization period
            displayChangeResetTimer?.Dispose();
            displayChangeResetTimer = new Timer(state =>
            {
                Log.Info("✅ MONITOR RECONFIGURATION COMPLETED - 5-phase sequence complete, capture timing re-enabled (adaptive model)");
                isDisplayChanging = false;
            }, null, DisplayChangeStabilizationMs, Timeout.Infinite);

            // Ensure we save the new steady-state layout for next time
            postStabilizationForceCaptureTimer?.Dispose();
            postStabilizationForceCaptureTimer = new Timer(state =>
            {
                try
                {
                    if (!suppressingSystemRepositions)
                    {
                        Log.Info("🧷 POST-STABILIZATION - Forcing a full layout capture for the current configuration (5-phase)");
                        ForceCaptureLayout();
                    }
                    else
                    {
                        Log.Info("🧷 POST-STABILIZATION - Suppression still active; deferring force capture until suppression ends");
                    }
                }
                catch (Exception ex)
                {
                    Log.Info("⚠️ Error during post-stabilization force capture (5-phase): {0}", ex.Message);
                }
            }, null, DisplayChangeStabilizationMs + PostRestoreForceCaptureDelayMs, Timeout.Infinite);
        }

        private void StartSuppressionWindow()
        {
            suppressingSystemRepositions = true;
            postRestoreSuppressionStart = DateTime.UtcNow;
            Log.Info("🛡️ SUPPRESSION - Treating window movements for next {0}ms as system-driven noise", PostRestoreRecaptureDeferralMs);
        }

        private bool IsWithinSuppression()
        {
            if (!suppressingSystemRepositions) return false;
            var elapsed = (DateTime.UtcNow - postRestoreSuppressionStart).TotalMilliseconds;
            if (elapsed > PostRestoreRecaptureDeferralMs)
            {
                suppressingSystemRepositions = false;
                Log.Info("🛡️ SUPPRESSION ENDED (timeout) - Resuming normal capture");
                return false;
            }
            return true;
        }

    private bool HasRecentUserInput(int thresholdMs)
        {
            try
            {
                var info = new User32.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<User32.LASTINPUTINFO>() };
                if (User32.GetLastInputInfo(ref info))
                {
                    int idleMs = Environment.TickCount - (int)info.dwTime;
                    return idleMs < thresholdMs;
                }
            }
            catch { }
            return false;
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

            Log.Debug("Attached window event hooks including EVENT_OBJECT_LOCATIONCHANGE for Win+Shift+Arrow detection");
        }

        private bool IsCaptureAllowed()
        {
            // Don't capture during session lock, restoration, or when explicitly ignoring
            if (isSessionLocked || ignoreCaptureRequests || isRestoring)
            {
                if (isRestoring)
                    Log.Debug("🚫 CAPTURE BLOCKED - Restoration in progress");
                else if (ignoreCaptureRequests)
                    Log.Debug("🚫 CAPTURE BLOCKED - Capture requests being ignored");
                return false;
            }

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
                        Log.Debug("🚀 Ignoring capture during startup stabilization period ({0}ms remaining)", 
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
                    Log.Debug("Delaying capture - only {0}ms since display change (need {1}ms)",
                        (int)timeSinceDisplayChange.TotalMilliseconds, MinDisplayChangeWaitMs);
                    return false;
                }
            }
            
            // Adaptive suppression: ignore early system-driven reposition noise
            if (IsWithinSuppression())
            {
                // New requirement: if the user starts clicking/typing, consider layout settled and END suppression early.
                if (HasRecentUserInput(SuppressCaptureUserInputResumeMs))
                {
                    suppressingSystemRepositions = false;
                    Log.Debug("🛡️ SUPPRESSION - Ending early due to user interaction (considered settled)");
                }
                else
                {
                    // Still within suppression window and no user input yet; keep suppressing.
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
            Log.Debug("=== MANUAL CAPTURE REQUESTED ===");

            LogCurrentState();

            lock (displayChangeLock)
            {
                // Force immediate capture of all windows without waiting for stabilization
                CaptureApplicationsOnCurrentDisplays(initialCapture: false, forceCapture: true);
            }

            Log.Debug("=== MANUAL CAPTURE COMPLETED ===");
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

                Log.Debug("=== Saved Layouts Summary ===");
                Log.Debug("Total saved display configurations: {0}", monitorApplications.Count);
                foreach (var config in monitorApplications)
                {
                    Log.Debug("Config '{0}': {1} windows", config.Key, config.Value.Count);
                }
                Log.Debug("============================");
            }
            catch (Exception ex)
            {
                Log.Debug("Error logging current state: {0}", ex.ToString());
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
                                Log.Debug("🎯 Filtered location change for {0}: {1} (monitor changed or significant movement)", eventTypeName, window.Title);
                                ScheduleDelayedLocationCapture(window, hwnd);
                            }
                            // Note: We don't log when we ignore location changes to avoid spam
                        }
                        else
                        {
                            // For other events (MOVESIZEEND, FOREGROUND, etc.), process immediately
                            Log.Debug("Individual window capture triggered by {0}: {1}", eventTypeName, window.Title);
                            CaptureIndividualWindow(window);
                        }
                    }
                }
                catch (Exception ex)
                {
                    string eventTypeName = GetEventTypeName(eventType);
                    Log.Debug("Error capturing individual window on {0}: {1}", eventTypeName, ex.Message);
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

                        Log.Debug("Updated window: {0} at ({1}, {2}) size {3}x{4}",
                            curDisplayMetrics.ApplicationName,
                            curDisplayMetrics.ScreenPosition.Left,
                            curDisplayMetrics.ScreenPosition.Top,
                            curDisplayMetrics.ScreenPosition.Width,
                            curDisplayMetrics.ScreenPosition.Height);
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("Error updating individual window {0}: {1}", window.Title, ex.Message);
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
                {
                    Log.Debug($"🚫 Excluded '{window?.Title}' - basic validity (HWnd={window?.HWnd:X8}, Visible={window?.Visible}, Enabled={window?.IsEnabled})");
                    return false;
                }

                // Log window details for Terminal-related windows
                bool isTerminalRelated = window.Title?.Contains("Terminal", StringComparison.OrdinalIgnoreCase) == true ||
                                        window.Title?.Contains("PowerShell", StringComparison.OrdinalIgnoreCase) == true ||
                                        window.Title?.Contains("Administrator", StringComparison.OrdinalIgnoreCase) == true ||
                                        window.ClassName?.Contains("CASCADIA", StringComparison.OrdinalIgnoreCase) == true;

                if (isTerminalRelated)
                {
                    Log.Debug($"🔍 TERMINAL ANALYSIS: '{window.Title}' (Class: {window.ClassName})");
                    Log.Debug($"  - IsChildWindow: {window.IsChildWindow}");
                    Log.Debug($"  - IsToolWindow: {window.IsToolWindow}");
                    Log.Debug($"  - IsNoActivate: {window.IsNoActivate}");
                    Log.Debug($"  - HasTaskbarButton: {window.HasTaskbarButton}");
                    Log.Debug($"  - IsAppWindow: {window.IsAppWindow}");
                    Log.Debug($"  - Parent: {(window.Parent != null ? $"HWND {window.Parent.HWnd:X8}" : "None")}");
                }

                // Exclude child windows, tool windows, no-activate windows
                if (window.IsChildWindow || window.IsToolWindow || window.IsNoActivate)
                {
                    if (isTerminalRelated)
                        Log.Debug($"🚫 TERMINAL EXCLUDED - '{window.Title}' - child/tool/noactivate (Child={window.IsChildWindow}, Tool={window.IsToolWindow}, NoActivate={window.IsNoActivate})");
                    return false;
                }

                // Must have taskbar button (main application windows)
                if (!window.HasTaskbarButton)
                {
                    if (isTerminalRelated)
                        Log.Debug($"🚫 TERMINAL EXCLUDED - '{window.Title}' - no taskbar button (IsAppWindow={window.IsAppWindow}, Parent={window.Parent != null})");
                    return false;
                }

                // Check if minimized and log it - include them for restoration purposes
                var windowPlacement = new WindowPlacement();
                User32.GetWindowPlacement(window.HWnd, ref windowPlacement);

                if (windowPlacement.ShowCmd == ShowWindowCommands.ShowMinimized)
                {
                    Log.Debug($"DEBUG: Including minimized window '{window.Title}' - will use WindowPlacement.NormalPosition for restoration");
                }

                // Exclude cloaked windows (UWP containers, system hidden windows)
                if (IsWindowCloaked(window.HWnd))
                {
                    if (isTerminalRelated)
                        Log.Debug($"🚫 TERMINAL EXCLUDED - '{window.Title}' - window cloaked");
                    return false;
                }

                // Exclude known system window classes
                var className = window.ClassName;
                if (className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                    className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                    className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                {
                    if (isTerminalRelated)
                        Log.Debug($"🚫 TERMINAL EXCLUDED - '{window.Title}' - system class ({className})");
                    return false;
                }

                if (isTerminalRelated)
                {
                    Log.Debug($"✅ TERMINAL INCLUDED - '{window.Title}' (Class: {window.ClassName})");
                }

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
                        Log.Debug("🚫 CAPTURE BLOCKED - Monitor reconfiguration in progress, ignoring capture requests. (suppressed {0} similar messages)", ignoreCaptureLogCount);
                        ignoreCaptureLogCount = 0;
                    }
                    else
                    {
                        Log.Debug("🚫 CAPTURE BLOCKED - Monitor reconfiguration in progress, ignoring capture requests.");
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

            Log.Debug("Window change detected - scheduling capture in {0}ms after stability is reached", DelayedCaptureTimeMs);
            delayedCaptureTimer.Change(DelayedCaptureTimeMs, Timeout.Infinite);
        }

        /**
         * Under some circumstances (such as after display changes) we want to cancel any pending capture that
         * may have triggered. This is most beneficial after display change to "throw away" any captures
         * that were initiated by rogue events that happened before we are notified of the display settings change.
         */
        private void CancelDelayedCapture()
        {
            Log.Debug("Cancelling delayed capture if pending");
            delayedCaptureTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void BeginCaptureApplicationsOnCurrentDisplays()
        {
            if (!IsCaptureAllowed())
            {
                Log.Debug("Ignoring capture request... IsCaptureAllowed() returned false");
                return;
            }

            try
            {
                // Skip stabilization check for normal window movements - only stabilize during display changes
                Log.Debug("Normal window movement detected - capturing immediately without stabilization check");
                CaptureApplicationsOnCurrentDisplays();
            }
            catch (Exception ex)
            {
                Log.Debug("Error during window capture: {0}", ex.Message);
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
                Log.Debug("Found {0} windows of interest to evaluate", appWindows.Count());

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

                Log.Debug("{0}{1}Capturing windows for display setting {2}",
                    initialCapture ? "Initial " : "",
                    forceCapture ? "Force " : "",
                    displayKey);

                if (updateApps.Count > 0)
                {
                    // Log captured windows in a clean format
                    foreach (string logEntry in updateLogs)
                    {
                        Log.Debug(logEntry);
                    }
                    Log.Debug("{0} windows captured", updateApps.Count);
                }
                else
                {
                    Log.Debug("No window changes detected");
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

            if (processId == 0)
            {
                Log.Debug("Skipping window {0} - no process id (HWND {1:X8})", window.Title, window.HWnd);
                curDisplayMetrics = null;
                return false;
            }

            curDisplayMetrics = new ApplicationDisplayMetrics
            {
                HWnd = window.HWnd,
                // ApplicationName retained for logging only
                ApplicationName = window.Process?.ProcessName ?? string.Empty,
                ProcessId = processId,
                WindowPlacement = windowPlacement,
                RecoverWindowPlacement = true,
                ScreenPosition = screenPosition
            };

            // Capture monitor identity for later boundary validation.
            try
            {
                var hMonitor = User32.MonitorFromWindow(window.HWnd, 2); // MONITOR_DEFAULTTONEAREST
                if (hMonitor != IntPtr.Zero)
                {
                    var mi = new MonitorInfo();
                    mi.StructureSize = Marshal.SizeOf(mi);
                    if (User32.GetMonitorInfo(hMonitor, ref mi))
                    {
                        curDisplayMetrics.MonitorDeviceName = mi.DeviceName;
                        curDisplayMetrics.MonitorBounds = mi.Monitor;
                    }
                }
            }
            catch { /* best-effort */ }

            bool needUpdate = forceUpdate;
            if (!needUpdate && !monitorApplications[displayKey].ContainsKey(curDisplayMetrics.Key))
            {
                Log.Debug("Window {0} ({1}) is new, will capture", window.Title, curDisplayMetrics.Key);
                needUpdate = true;
            }
            else if (!needUpdate)
            {
                ApplicationDisplayMetrics prevDisplayMetrics = monitorApplications[displayKey][curDisplayMetrics.Key];
                if (prevDisplayMetrics.ProcessId != curDisplayMetrics.ProcessId)
                {
                    // key collision between dead window and new window with the same hwnd
                    Log.Debug("Window {0} ({1}) process ID changed, will capture", window.Title, curDisplayMetrics.Key);
                    monitorApplications[displayKey].Remove(curDisplayMetrics.Key);
                    needUpdate = true;
                }
                else if (!prevDisplayMetrics.ScreenPosition.Equals(curDisplayMetrics.ScreenPosition))
                {
                    Log.Debug("Window {0} ({1}) position changed, will capture", window.Title, curDisplayMetrics.Key);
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
            restorationStartTime = DateTime.UtcNow;

            // Fresh token for this restoration only, so a user cancellation does not leak into
            // subsequent restorations.
            restorationTokenSource?.Dispose();
            restorationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(shutdownTokenSource.Token);
            var restorationToken = restorationTokenSource.Token;

            try { RestorationStarted?.Invoke(); } catch { }

            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        Log.Write("Restoration task started, beginning restoration directly (no additional stabilization)");
                        RestoreApplicationsOnCurrentDisplays(cancellationToken: restorationToken);
                        Log.Write("Restoration completed successfully");
                    }
                    catch (OperationCanceledException)
                    {
                        Log.Write("Window restoration was cancelled part-way through");
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Error during window restoration: {0}", ex.ToString());
                    }
                }, restorationToken);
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

        public void CancelRestoration()
        {
            if (!isRestoring) return;
            try
            {
                Log.Write("🛑 Restoration cancellation requested by user");
                restorationTokenSource?.Cancel();
                try { RestorationCancelled?.Invoke(); } catch { }
            }
            catch (Exception ex)
            {
                Log.Write("Error while cancelling restoration: {0}", ex.Message);
            }
        }

        private void ResetRestorationState()
        {
            Log.Write("Restoration cleanup: resetting flags");
            isRestoring = false;

            // Wait a moment before re-enabling captures to let the restoration settle
            Log.Write("✅ RESTORATION COMPLETED - Waiting before re-enabling capture requests");

            // START suppression window BEFORE re-enabling captures to prevent feedback loop
            if (!suppressingSystemRepositions)
            {
                StartSuppressionWindow();
            }

            // Re-enable capture requests after restoration with additional delay
            // Use timer to delay the re-enabling to prevent capturing transitional states
            var reEnableTimer = new Timer(state =>
            {
                ignoreCaptureRequests = false;
                Log.Write("✅ CAPTURE RE-ENABLED - Restoration process completed, capture requests re-enabled (with delay)");
            }, null, 2000, Timeout.Infinite); // 2 second delay

            // Don't schedule immediate capture during display changes - let the timer handle it
            if (!isDisplayChanging)
            {
                Log.Write("Scheduling post-restoration capture in {0}ms (after suppression ends)", DelayedCaptureTimeMs + 12000);
                delayedCaptureTimer.Change(DelayedCaptureTimeMs + 12000, Timeout.Infinite); // Extra delay to avoid capturing during suppression
            }
            else
            {
                Log.Write("Skipping post-restoration capture - display change still in progress");
                var timeSinceDisplayChange = DateTime.Now - lastDisplayChange;
                Log.Write("Time since last display change: {0}ms", timeSinceDisplayChange.TotalMilliseconds);
            }

            // Start drift correction cycle (some apps like Windows Terminal reposition themselves shortly after our restore)
            StartDriftCorrectionCycle();

            try { RestorationCompleted?.Invoke(); } catch { }
        }

        private void RestoreApplicationsOnCurrentDisplays(string displayKey = null, CancellationToken cancellationToken = default)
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

                        // An exact display-configuration match always wins when it holds anything at all.
                        // Fall back to a "similar" configuration only when we have nothing for this key.
                        //
                        // This previously discarded any exact match holding fewer than 5 windows in favour
                        // of a similar configuration with more. That meant a legitimate small layout - a
                        // single-monitor setup with three windows open, say - would be overwritten by a
                        // different configuration's layout entirely.
                        bool haveExactLayout = monitorApplications.ContainsKey(displayKey)
                                               && monitorApplications[displayKey].Count > 0;

                        if (!haveExactLayout)
                        {
                            var currentMetrics = DesktopDisplayMetrics.Capture();
                            var similarKey = DiagnosticHelper.FindSimilarDisplayConfiguration(monitorApplications, currentMetrics);

                            if (similarKey != null && monitorApplications[similarKey].Count > 0)
                            {
                                Log.Write("No layout saved for {0}; falling back to similar display configuration {1} ({2} windows)",
                                    displayKey,
                                    similarKey,
                                    monitorApplications[similarKey].Count);
                                matchingDisplayKey = similarKey;
                            }
                            else
                            {
                                Log.Write("Unknown display configuration {0} and no similar configuration found", displayKey);
                                return;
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
                        int matchedWindowCount = 0; // direct key matches
                        int fallbackMatchedCount = 0; // process-name unique fallback matches
                        int multiInstanceMatchedCount = 0; // multi-instance heuristic matches
                        int postVerificationAdjustments = 0; // corrective adjustments after verification
                        var matchedSavedKeys = new HashSet<string>();
                        var matchedWindowHandles = new HashSet<IntPtr>();
                        var expectedWindowPlacements = new Dictionary<IntPtr, ApplicationDisplayMetrics>(); // expected metrics for matched windows

                        // Capture current window list once (used for fallback pass)
                        var currentWindows = WindowHelper.CaptureWindowsOfInterest().ToList();
                        foreach (var window in currentWindows)
                        {
                            // Honour "Cancel Restoration" between windows rather than only before starting.
                            cancellationToken.ThrowIfCancellationRequested();
                            currentWindowCount++;
                    var procName = window.Process.ProcessName;
                    if (procName.Contains("CodeSetup")) // SFA: What's this about??? seems almost too specific!
                    {
                        // prevent hang in SetWindowPlacement()
                        continue;
                    }

                    var procId = window.Process != null ? (uint)window.Process.Id : 0;
                    if (procId == 0)
                    {
                        Log.Write("Skipping current window with unknown PID (HWND {0:X8})", (long)window.HWnd);
                        continue;
                    }
                    var applicationKey = ApplicationDisplayMetrics.GetKey(window.HWnd, procId);
                    Log.Write("Checking current window key: {0} (Process: {1})", applicationKey, procName);

                    if (monitorApplications[matchingDisplayKey].ContainsKey(applicationKey))
                    {
                        matchedWindowCount++;
                        matchedSavedKeys.Add(applicationKey);
                        matchedWindowHandles.Add(window.HWnd);
                        Log.Write("Found matching saved window for: {0}", applicationKey);
                        var prevDisplayMetrics = monitorApplications[matchingDisplayKey][applicationKey];
                        expectedWindowPlacements[window.HWnd] = prevDisplayMetrics;
                        // Guard against HWND reuse across processes
                        if (prevDisplayMetrics.ProcessId != 0 && prevDisplayMetrics.ProcessId != (uint)(window.Process?.Id ?? 0))
                        {
                            Log.Write("Skipping restore for {0}: saved PID {1} != current PID {2}", 
                                applicationKey, prevDisplayMetrics.ProcessId, window.Process?.Id ?? -1);
                            continue;
                        }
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
                                
                                // If SetWindowPlacement failed with access denied, try elevated window restoration
                                if (!success && IsAccessDeniedError())
                                {
                                    var targetRect = prevDisplayMetrics.ScreenPosition;
                                    success = TryRestoreElevatedWindow(window.HWnd, targetRect, window.Process.ProcessName);
                                    Log.Write("🔧 Elevated restoration result for {0} (toggle to normal): {1}", window.Process.ProcessName, success);
                                }
                                
                                windowPlacement.ShowCmd = prevCmd;

                                Log.Write("Toggling to normal window state for: ({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                    window.Process.ProcessName,
                                    windowPlacement.NormalPosition.Left,
                                    windowPlacement.NormalPosition.Top,
                                    windowPlacement.NormalPosition.Width,
                                    windowPlacement.NormalPosition.Height,
                                    success);

                                // If the target state is maximized, explicitly move the window to the saved screen
                                // position before applying the final maximized placement. This reduces chances of
                                // Windows picking the wrong monitor when maximizing.
                                if (prevCmd == ShowWindowCommands.ShowMaximized)
                                {
                                    var savedRect = prevDisplayMetrics.ScreenPosition;
                                    success = User32.SetWindowPos(
                                        window.HWnd,
                                        IntPtr.Zero,
                                        savedRect.Left,
                                        savedRect.Top,
                                        savedRect.Width,
                                        savedRect.Height,
                                        (uint)(SetWindowPosFlags.IgnoreZOrder
                                               | SetWindowPosFlags.AsynchronousWindowPosition
                                               | SetWindowPosFlags.DoNotActivate));

                                    CheckWin32ErrorWithContext(success, window.Process.ProcessName, "SetWindowPos (pre-maximize)", ref accessDeniedCount);
                                    Log.Write("Pre-maximize reposition: SetWindowPos({0} [{1}x{2}]-[{3}x{4}]) - {5}",
                                        window.Process.ProcessName,
                                        savedRect.Left,
                                        savedRect.Top,
                                        savedRect.Width,
                                        savedRect.Height,
                                        success);
                                }
                            }

                            // Set final window placement data - sets "normal" position for all windows (used for de-snapping and screen ID'ing)
                            success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(window.HWnd, ref windowPlacement),
                                window.Process.ProcessName, "SetWindowPlacement", ref accessDeniedCount);

                            // If SetWindowPlacement failed with access denied, try elevated window restoration
                            if (!success && IsAccessDeniedError())
                            {
                                var targetRect = prevDisplayMetrics.ScreenPosition;
                                success = TryRestoreElevatedWindow(window.HWnd, targetRect, window.Process.ProcessName);
                                Log.Write("🔧 Elevated restoration result for {0}: {1}", window.Process.ProcessName, success);
                            }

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

                // --- Fallback restoration pass using unique process names ---
                try
                {
                    var savedWindowsDict = monitorApplications[matchingDisplayKey];
                    var unmatchedSaved = savedWindowsDict
                        .Where(kvp => !matchedSavedKeys.Contains(kvp.Key))
                        .Select(kvp => kvp.Value)
                        .ToList();
                    var unmatchedCurrent = currentWindows
                        .Where(w => !matchedWindowHandles.Contains(w.HWnd))
                        .ToList();

                    // Build uniqueness maps (only processes with exactly one window on each side)
                    var savedGroups = unmatchedSaved
                        .Where(s => !string.IsNullOrWhiteSpace(s.ApplicationName))
                        .GroupBy(s => s.ApplicationName, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    var currentGroups = unmatchedCurrent
                        .Where(w => w.Process != null && !string.IsNullOrWhiteSpace(w.Process.ProcessName))
                        .GroupBy(w => w.Process.ProcessName, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    foreach (var kv in savedGroups)
                    {
                        if (!currentGroups.TryGetValue(kv.Key, out var window))
                            continue;

                        var prevDisplayMetrics = kv.Value;
                        var newKey = ApplicationDisplayMetrics.GetKey(window.HWnd, (uint)(window.Process?.Id ?? 0));
                        Log.Write("🔄 FALLBACK MATCH - Unique process '{0}' (saved key {1} → new key {2})", kv.Key, prevDisplayMetrics.Key, newKey);

                        try
                        {
                            var windowPlacement = prevDisplayMetrics.WindowPlacement;
                            ApplicationDisplayMetrics curDisplayMetrics = null;
                            HasWindowChanged(matchingDisplayKey, window, out curDisplayMetrics, false);

                            bool success;
                            if (windowPlacement.ShowCmd != ShowWindowCommands.Normal)
                            {
                                var prevCmd = windowPlacement.ShowCmd;
                                windowPlacement.ShowCmd = ShowWindowCommands.Normal;
                                success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(window.HWnd, ref windowPlacement), window.Process.ProcessName, "SetWindowPlacement (toggle to normal/fallback)", ref accessDeniedCount);
                                windowPlacement.ShowCmd = prevCmd;
                                if (prevCmd == ShowWindowCommands.ShowMaximized)
                                {
                                    var savedRect = prevDisplayMetrics.ScreenPosition;
                                    success = User32.SetWindowPos(window.HWnd, IntPtr.Zero, savedRect.Left, savedRect.Top, savedRect.Width, savedRect.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.AsynchronousWindowPosition | SetWindowPosFlags.DoNotActivate));
                                    CheckWin32ErrorWithContext(success, window.Process.ProcessName, "SetWindowPos (pre-maximize/fallback)", ref accessDeniedCount);
                                }
                            }

                            success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(window.HWnd, ref windowPlacement), window.Process.ProcessName, "SetWindowPlacement (fallback)", ref accessDeniedCount);
                            if (windowPlacement.ShowCmd != ShowWindowCommands.ShowMinimized && windowPlacement.ShowCmd != ShowWindowCommands.ShowMaximized)
                            {
                                var rect = prevDisplayMetrics.ScreenPosition;
                                success = User32.SetWindowPos(window.HWnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.AsynchronousWindowPosition | SetWindowPosFlags.DoNotActivate));
                                CheckWin32ErrorWithContext(success, window.Process.ProcessName, "SetWindowPos (fallback)", ref accessDeniedCount);
                            }
                            successCount++;
                            fallbackMatchedCount++;
                            matchedWindowHandles.Add(window.HWnd);
                            matchedSavedKeys.Add(prevDisplayMetrics.Key);
                            expectedWindowPlacements[window.HWnd] = prevDisplayMetrics;
                            Log.Write("✅ FALLBACK RESTORE SUCCESS - '{0}'", kv.Key);
                        }
                        catch (Exception ex)
                        {
                            failureCount++;
                            Log.Write("⚠️ FALLBACK RESTORE FAILED - '{0}': {1}", kv.Key, ex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ Fallback restoration pass error: {0}", ex.Message);
                }

                // --- Multi-instance heuristic pass (title/size/position similarity within same process name) ---
                try
                {
                    var savedWindowsDict = monitorApplications[matchingDisplayKey];
                    var remainingSaved = savedWindowsDict
                        .Where(kvp => !matchedSavedKeys.Contains(kvp.Key))
                        .Select(kvp => kvp.Value)
                        .ToList();
                    var remainingCurrent = currentWindows
                        .Where(w => !matchedWindowHandles.Contains(w.HWnd))
                        .ToList();

                    // Group by process name (case-insensitive)
                    var savedByProcess = remainingSaved
                        .Where(s => !string.IsNullOrWhiteSpace(s.ApplicationName))
                        .GroupBy(s => s.ApplicationName, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
                    var currentByProcess = remainingCurrent
                        .Where(w => w.Process != null && !string.IsNullOrWhiteSpace(w.Process.ProcessName))
                        .GroupBy(w => w.Process.ProcessName, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                    foreach (var proc in savedByProcess.Keys)
                    {
                        if (!currentByProcess.TryGetValue(proc, out var curList)) continue;
                        var savedList = savedByProcess[proc];
                        if (savedList.Count < 2 || curList.Count < 2) continue; // only multi-instance scenarios

                        Log.Write("🔍 MULTI-INSTANCE HEURISTIC - Attempting to map {0} saved → {1} current windows for process '{2}'", savedList.Count, curList.Count, proc);

                        var taken = new HashSet<IntPtr>();
                        foreach (var saved in savedList)
                        {
                            SystemWindow bestWindow = null;
                            double bestScore = double.MaxValue;
                            foreach (var cur in curList)
                            {
                                if (taken.Contains(cur.HWnd)) continue;
                                double score = ComputeMultiInstanceMatchScore(saved, cur);
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestWindow = cur;
                                }
                            }

                            // Accept match if score under threshold
                            if (bestWindow != null && bestScore < 2.2) // empirical threshold
                            {
                                try
                                {
                                    Log.Write("🔄 MULTI-INSTANCE MATCH ({0:0.00}) - '{1}' savedKey {2} ↔ HWND {3:X8} title '{4}'", bestScore, proc, saved.Key, (long)bestWindow.HWnd, bestWindow.Title);
                                    var windowPlacement = saved.WindowPlacement;
                                    bool success;
                                    if (windowPlacement.ShowCmd != ShowWindowCommands.Normal)
                                    {
                                        var prevCmd = windowPlacement.ShowCmd;
                                        windowPlacement.ShowCmd = ShowWindowCommands.Normal;
                                        success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(bestWindow.HWnd, ref windowPlacement), proc, "SetWindowPlacement (toggle to normal/multi)", ref accessDeniedCount);
                                        windowPlacement.ShowCmd = prevCmd;
                                        if (prevCmd == ShowWindowCommands.ShowMaximized)
                                        {
                                            var savedRect = saved.ScreenPosition;
                                            success = User32.SetWindowPos(bestWindow.HWnd, IntPtr.Zero, savedRect.Left, savedRect.Top, savedRect.Width, savedRect.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.AsynchronousWindowPosition | SetWindowPosFlags.DoNotActivate));
                                            CheckWin32ErrorWithContext(success, proc, "SetWindowPos (pre-maximize/multi)", ref accessDeniedCount);
                                        }
                                    }
                                    success = CheckWin32ErrorWithContext(SafeSetWindowPlacement(bestWindow.HWnd, ref windowPlacement), proc, "SetWindowPlacement (multi)", ref accessDeniedCount);
                                    if (windowPlacement.ShowCmd != ShowWindowCommands.ShowMinimized && windowPlacement.ShowCmd != ShowWindowCommands.ShowMaximized)
                                    {
                                        var rect = saved.ScreenPosition;
                                        success = User32.SetWindowPos(bestWindow.HWnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.AsynchronousWindowPosition | SetWindowPosFlags.DoNotActivate));
                                        CheckWin32ErrorWithContext(success, proc, "SetWindowPos (multi)", ref accessDeniedCount);
                                    }
                                    successCount++;
                                    multiInstanceMatchedCount++;
                                    taken.Add(bestWindow.HWnd);
                                    matchedWindowHandles.Add(bestWindow.HWnd);
                                    matchedSavedKeys.Add(saved.Key);
                                    expectedWindowPlacements[bestWindow.HWnd] = saved;
                                }
                                catch (Exception ex)
                                {
                                    failureCount++;
                                    Log.Write("⚠️ MULTI-INSTANCE RESTORE FAILED - '{0}': {1}", proc, ex.Message);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ Multi-instance heuristic pass error: {0}", ex.Message);
                }

                // --- Post-restore verification pass ---
                Log.Write("🔍 STARTING VERIFICATION PASS - Checking {0} expected placements", expectedWindowPlacements.Count);
                try
                {
                    const int POSITION_TOLERANCE = 50; // pixels - increased for multi-monitor scenarios
                    const int SIZE_TOLERANCE = 50; // pixels - increased for DPI variations
                    int totalChecked = 0;
                    int totalMismatched = 0;
                    int totalMonitorMismatches = 0;
                    int totalSpanningDetected = 0;
                    
                    foreach (var kv in expectedWindowPlacements.ToList())
                    {
                        var hwnd = kv.Key;
                        var expected = kv.Value;
                        if (!User32.IsWindow(hwnd)) continue;
                        var rect = new RECT();
                        if (!User32.GetWindowRect(hwnd, ref rect)) continue;

                        totalChecked++;
                        var positionOffX = Math.Abs(rect.Left - expected.ScreenPosition.Left);
                        var positionOffY = Math.Abs(rect.Top - expected.ScreenPosition.Top);
                        var sizeOffW = Math.Abs(rect.Width - expected.ScreenPosition.Width);
                        var sizeOffH = Math.Abs(rect.Height - expected.ScreenPosition.Height);

                        bool significantlyOff = positionOffX > POSITION_TOLERANCE ||
                                                 positionOffY > POSITION_TOLERANCE ||
                                                 sizeOffW > SIZE_TOLERANCE ||
                                                 sizeOffH > SIZE_TOLERANCE;

                        // Determine current monitor and if the window spans multiple monitors
                        bool monitorMismatch = false;
                        bool spansMonitors = false;
                        try
                        {
                            var hMon = User32.MonitorFromWindow(hwnd, 2); // nearest
                            if (hMon != IntPtr.Zero && !string.IsNullOrWhiteSpace(expected.MonitorDeviceName))
                            {
                                var mi = new MonitorInfo();
                                mi.StructureSize = Marshal.SizeOf(mi);
                                if (User32.GetMonitorInfo(hMon, ref mi))
                                {
                                    if (!string.Equals(mi.DeviceName, expected.MonitorDeviceName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        // Treat as mismatch only if the expected rect lies predominantly inside its original monitor bounds.
                                        // Standard rectangle intersection: right edge is the smaller of the two rights,
                                        // left edge is the LARGER of the two lefts. Using exp.Right on both sides (as this
                                        // did previously) ignored the monitor's left/top edges entirely and reported
                                        // overlap for windows nowhere near the expected monitor.
                                        var exp = expected.MonitorBounds;
                                        int intersectionWidth = Math.Max(0, Math.Min(rect.Right, exp.Right) - Math.Max(rect.Left, exp.Left));
                                        int intersectionHeight = Math.Max(0, Math.Min(rect.Bottom, exp.Bottom) - Math.Max(rect.Top, exp.Top));
                                        if (intersectionWidth * intersectionHeight > (exp.Width * exp.Height) / 3) // >33% overlap
                                        {
                                            monitorMismatch = true;
                                        }
                                    }

                                    // Spanning detection: if more than 5% of width or height exceeds the monitor bounds on either side
                                    if (rect.Left < mi.Monitor.Left - 5 || rect.Right > mi.Monitor.Right + 5)
                                    {
                                        spansMonitors = true;
                                    }
                                }
                            }
                        }
                        catch { }

                        if (monitorMismatch) totalMonitorMismatches++;
                        if (spansMonitors) totalSpanningDetected++;

                        // Log all coordinate comparisons for debugging
                        Log.Write("🔍 VERIFY HWND {0:X8} ({1}): Actual=[{2},{3} {4}x{5}] Expected=[{6},{7} {8}x{9}] Delta=[{10},{11} {12}x{13}] {14}",
                            (long)hwnd, expected.ApplicationName ?? "unknown",
                            rect.Left, rect.Top, rect.Width, rect.Height,
                            expected.ScreenPosition.Left, expected.ScreenPosition.Top, expected.ScreenPosition.Width, expected.ScreenPosition.Height,
                            positionOffX, positionOffY, sizeOffW, sizeOffH,
                            significantlyOff ? "❌MISMATCH" : "✅OK");

                        if (significantlyOff || monitorMismatch || spansMonitors)
                        {
                            totalMismatched++;
                            // Attempt one corrective reposition (skip maximized/minimized windows)
                            if (expected.WindowPlacement.ShowCmd == ShowWindowCommands.Normal)
                            {
                                var r = expected.ScreenPosition;
                                bool success = User32.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.AsynchronousWindowPosition | SetWindowPosFlags.DoNotActivate));
                                if (success)
                                {
                                    postVerificationAdjustments++;
                                    Log.Write("🔁 VERIFICATION ADJUST - Corrected window HWND {0:X8} from [{1},{2} {3}x{4}] → [{5},{6} {7}x{8}] (monitorMismatch={9} spans={10})", 
                                        (long)hwnd, rect.Left, rect.Top, rect.Width, rect.Height, r.Left, r.Top, r.Width, r.Height, monitorMismatch, spansMonitors);
                                }
                                else
                                {
                                    Log.Write("⚠️ VERIFICATION ADJUST FAILED - HWND {0:X8}", (long)hwnd);
                                }
                            }
                            else
                            {
                                Log.Write("⚠️ VERIFICATION SKIP - HWND {0:X8} not normal state (ShowCmd={1})", (long)hwnd, expected.WindowPlacement.ShowCmd);
                            }
                        }
                    }
                    
                    Log.Write("🔍 VERIFICATION SUMMARY - Checked {0} windows, {1} mismatched (tolerance: {2}px position, {3}px size) MonitorMismatches={4} Spanning={5}", 
                        totalChecked, totalMismatched, POSITION_TOLERANCE, SIZE_TOLERANCE, totalMonitorMismatches, totalSpanningDetected);
                    // Persist expected placements for drift correction (only those we actually verified)
                    lastRestorationExpectedPlacements = new Dictionary<IntPtr, ApplicationDisplayMetrics>(expectedWindowPlacements);
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ Post-restore verification error: {0}", ex.Message);
                }

                // Summary logging (updated with fallback stats)
                Log.Write("Restoration analysis: Found {0} current windows, {1} direct key matches, {2} fallback matches, {3} multi-instance matches, attempting to restore {4}",
                    currentWindowCount, matchedWindowCount, fallbackMatchedCount, multiInstanceMatchedCount, matchedWindowCount + fallbackMatchedCount + multiInstanceMatchedCount);

                if (accessDeniedCount > 0)
                {
                    Log.Write("Restoration completed: {0} successful, {1} failed ({2} access denied, {3} verification adjustments). " +
                             "Access denied errors typically occur with elevated processes, system windows, or UWP apps.",
                        successCount, failureCount, accessDeniedCount, postVerificationAdjustments);
                }
                else
                {
                    Log.Write("Restoration completed: {0} successful, {1} failed ({2} verification adjustments)", successCount, failureCount, postVerificationAdjustments);
                }

                Log.Write("Restored windows position for display setting {0}", displayKey);
                    }
                    catch (OperationCanceledException)
                    {
                        // User hit "Cancel Restoration". Not an error - stop where we are and let
                        // ResetRestorationState clean up. Windows already moved stay where they are.
                        Log.Write("🛑 RESTORATION CANCELLED - Stopping part-way; windows already moved stay where they are");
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

        private static bool IsAccessDeniedError()
        {
            return Marshal.GetLastWin32Error() == 5; // ERROR_ACCESS_DENIED
        }

        /// <summary>
        /// Attempts to restore an elevated/protected window using alternative methods when SetWindowPlacement fails
        /// </summary>
        private static bool TryRestoreElevatedWindow(IntPtr hwnd, RECT targetRect, string processName)
        {
            try
            {
                Log.Write("🔧 Attempting elevated window restoration for {0} using alternative methods", processName);

                // Method 1: Try to restore the window using SendMessage with SC_RESTORE first
                User32.SendMessage(hwnd, User32.WM_SYSCOMMAND, new IntPtr(User32.SC_RESTORE), IntPtr.Zero);
                Thread.Sleep(50); // Small delay for the command to take effect

                // Method 2: Try SetWindowPos with SWP_NOZORDER flag (sometimes works when SetWindowPlacement doesn't)
                bool success = User32.SetWindowPos(hwnd, IntPtr.Zero, 
                    targetRect.Left, targetRect.Top, 
                    targetRect.Width, targetRect.Height,
                    User32.SWP_NOZORDER | User32.SWP_NOACTIVATE);

                if (!success)
                {
                    // Method 3: Try using SendMessage to position the window (asks the window to move itself)
                    IntPtr lParam = (IntPtr)((targetRect.Top << 16) | (targetRect.Left & 0xFFFF));
                    User32.SendMessage(hwnd, User32.WM_MOVE, IntPtr.Zero, lParam);
                    
                    // Try to resize using WM_SIZE
                    IntPtr sizeParam = (IntPtr)((targetRect.Height << 16) | (targetRect.Width & 0xFFFF));
                    User32.SendMessage(hwnd, User32.WM_SIZE, new IntPtr(User32.SIZE_RESTORED), sizeParam);
                    
                    success = true; // SendMessage doesn't return failure, so assume it worked
                    Log.Write("🔧 Used SendMessage method for elevated window {0}", processName);
                }
                else
                {
                    Log.Write("🔧 SetWindowPos succeeded for elevated window {0}", processName);
                }

                return success;
            }
            catch (Exception ex)
            {
                Log.Write("🔧 Elevated window restoration failed for {0}: {1}", processName, ex.Message);
                return false;
            }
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
                    // Cancel any ongoing async operations. Cancelling the shutdown source also
                    // cancels the linked per-restoration source.
                    shutdownTokenSource.Cancel();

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
                    postStabilizationForceCaptureTimer?.Dispose();
                    displayChangeResetTimer?.Dispose();
                    driftCorrectionTimer?.Dispose();

                    // Dispose location change timers and clear trackers
                    foreach (var timer in locationChangeTimers.Values)
                    {
                        timer?.Dispose();
                    }
                    locationChangeTimers.Clear();
                    windowLocationTrackers.Clear();

                    driftCorrectionTimer?.Dispose();

                    // Dispose cancellation token source
                    restorationTokenSource?.Dispose();
                    shutdownTokenSource?.Dispose();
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

        // --- Drift correction (post-restoration re-verification) ---
        private void StartDriftCorrectionCycle()
        {
            // Only run if we actually restored windows
            if (lastRestorationExpectedPlacements == null || lastRestorationExpectedPlacements.Count == 0)
            {
                return;
            }

            // Run up to 4 passes (at ~1.5s, 3s, 4.5s, 6s after restoration)
            driftCorrectionPassesRemaining = 4;
            driftCorrectionTimer?.Dispose();
            driftCorrectionTimer = new System.Threading.Timer(_ =>
            {
                try
                {
                    RunDriftCorrectionPass();
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ Drift correction pass error: {0}", ex.Message);
                }
            }, null, 1500, Timeout.Infinite); // first pass after 1.5s
            Log.Write("🧭 DRIFT CORRECTION - Scheduled drift verification passes (4) starting in 1500ms");
        }

        private void RunDriftCorrectionPass()
        {
            if (driftCorrectionPassesRemaining <= 0 || lastRestorationExpectedPlacements == null)
            {
                return;
            }

            int passIndex = 5 - driftCorrectionPassesRemaining; // 0-based

            // Never fight the user. Drift correction exists to undo *system*-driven repositioning
            // that happens in the seconds after a restore. If the user has touched the keyboard or
            // mouse, treat the layout as theirs from here on and abandon the remaining passes -
            // otherwise a window they just dragged gets yanked back, up to four times.
            if (HasRecentUserInput(SuppressCaptureUserInputResumeMs))
            {
                Log.Write("🧭 DRIFT CORRECTION - User interaction detected; abandoning remaining passes ({0} left)",
                    driftCorrectionPassesRemaining);
                driftCorrectionPassesRemaining = 0;
                return;
            }

            const int POSITION_TOLERANCE = 80; // Be lenient (multi-monitor / DPI scaling)
            const int SIZE_TOLERANCE = 80;
            int corrections = 0;
            int examined = 0;

            foreach (var kv in lastRestorationExpectedPlacements.ToList())
            {
                var hwnd = kv.Key;
                if (!User32.IsWindow(hwnd)) continue;
                examined++;
                var expected = kv.Value;
                var rect = new RECT();
                if (!User32.GetWindowRect(hwnd, ref rect)) continue;

                var positionOffX = Math.Abs(rect.Left - expected.ScreenPosition.Left);
                var positionOffY = Math.Abs(rect.Top - expected.ScreenPosition.Top);
                var sizeOffW = Math.Abs(rect.Width - expected.ScreenPosition.Width);
                var sizeOffH = Math.Abs(rect.Height - expected.ScreenPosition.Height);

                bool off = positionOffX > POSITION_TOLERANCE || positionOffY > POSITION_TOLERANCE || sizeOffW > SIZE_TOLERANCE || sizeOffH > SIZE_TOLERANCE;

                // Monitor mismatch / spanning detection
                bool monitorMismatch = false;
                bool spansMonitors = false;
                try
                {
                    var hMon = User32.MonitorFromWindow(hwnd, 2);
                    if (hMon != IntPtr.Zero)
                    {
                        var mi = new MonitorInfo();
                        mi.StructureSize = Marshal.SizeOf(mi);
                        if (User32.GetMonitorInfo(hMon, ref mi))
                        {
                            if (!string.IsNullOrWhiteSpace(expected.MonitorDeviceName) && !string.Equals(mi.DeviceName, expected.MonitorDeviceName, StringComparison.OrdinalIgnoreCase))
                            {
                                monitorMismatch = true;
                            }
                            if (rect.Left < mi.Monitor.Left - 5 || rect.Right > mi.Monitor.Right + 5)
                            {
                                spansMonitors = true;
                            }
                        }
                    }
                }
                catch { }

                if (!off && !monitorMismatch && !spansMonitors) continue;

                // If window was maximized we skip unless it's one of our high-priority windows (Terminal / WindowMagic / Code)
                bool highPriority = (expected.ApplicationName?.Contains("terminal", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                    (expected.ApplicationName?.Contains("windowmagic", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                    (expected.ApplicationName?.Contains("powershell", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                    (expected.ApplicationName?.Contains("code", StringComparison.OrdinalIgnoreCase) ?? false);

                if (expected.WindowPlacement.ShowCmd != ShowWindowCommands.Normal && !highPriority)
                {
                    continue;
                }

                // Attempt corrective move (restore -> move -> re-maximize if needed for high priority)
                try
                {
                    var wp = expected.WindowPlacement; // copy
                    if (wp.ShowCmd != ShowWindowCommands.Normal)
                    {
                        var prevCmd = wp.ShowCmd;
                        wp.ShowCmd = ShowWindowCommands.Normal;
                        SafeSetWindowPlacement(hwnd, ref wp);
                        Thread.Sleep(30);
                        wp.ShowCmd = prevCmd; // restore after positioning below
                    }

                    var r = expected.ScreenPosition;
                    bool positioned = User32.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, (uint)(SetWindowPosFlags.IgnoreZOrder | SetWindowPosFlags.DoNotActivate));
                    if (positioned)
                    {
                        corrections++;
                        Log.Write("🧭 DRIFT CORRECTED (pass {0}) HWND {1:X8} -> [{2},{3} {4}x{5}] (delta was {6},{7} {8}x{9} monitorMismatch={10} spans={11})", passIndex, (long)hwnd, r.Left, r.Top, r.Width, r.Height, positionOffX, positionOffY, sizeOffW, sizeOffH, monitorMismatch, spansMonitors);
                        if (expected.WindowPlacement.ShowCmd == ShowWindowCommands.ShowMaximized)
                        {
                            var wp2 = expected.WindowPlacement;
                            SafeSetWindowPlacement(hwnd, ref wp2);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ DRIFT CORRECTION FAILED HWND {0:X8}: {1}", (long)hwnd, ex.Message);
                }
            }

            Log.Write("🧭 DRIFT CORRECTION PASS {0} - Examined {1}, Corrections {2}", passIndex, examined, corrections);
            driftCorrectionPassesRemaining--;

            // A pass that corrected nothing means the layout has settled. Stop rather than burning
            // the remaining passes (and the remaining seconds of the user staring at it).
            if (corrections == 0)
            {
                Log.Write("🧭 DRIFT CORRECTION - Layout settled after pass {0}; skipping {1} remaining pass(es)",
                    passIndex, driftCorrectionPassesRemaining);
                driftCorrectionPassesRemaining = 0;
                return;
            }

            if (driftCorrectionPassesRemaining > 0)
            {
                driftCorrectionTimer.Change(1500, Timeout.Infinite); // schedule next pass
            }
            else
            {
                Log.Write("🧭 DRIFT CORRECTION - Completed all passes");
            }
        }

        // --- Heuristic helpers ---
        private static double ComputeMultiInstanceMatchScore(ApplicationDisplayMetrics saved, SystemWindow current)
        {
            // Title similarity (1 = perfect, 0 = none)
            double titleSim = ComputeTitleSimilarity(saved, current);
            double titleComponent = 1 - titleSim; // convert to distance component

            // Size similarity (area based)
            var sRect = saved.ScreenPosition;
            var cRect = current.Position; // includes borders; acceptable for relative comparison
            double savedArea = Math.Max(1, sRect.Width * sRect.Height);
            double currentArea = Math.Max(1, cRect.Width * cRect.Height);
            double areaDiffRatio = Math.Abs(savedArea - currentArea) / Math.Max(savedArea, currentArea); // 0..1

            // Center distance (normalized)
            double sCx = sRect.Left + sRect.Width / 2.0;
            double sCy = sRect.Top + sRect.Height / 2.0;
            double cCx = cRect.Left + cRect.Width / 2.0;
            double cCy = cRect.Top + cRect.Height / 2.0;
            double centerDistance = Math.Sqrt(Math.Pow(sCx - cCx, 2) + Math.Pow(sCy - cCy, 2));
            // Normalize by 1000px (rough heuristic); clamp
            double centerComponent = Math.Min(1.5, centerDistance / 1000.0);

            // Composite score (lower is better)
            return titleComponent * 1.2 + areaDiffRatio * 0.8 + centerComponent * 0.6;
        }

        private static double ComputeTitleSimilarity(ApplicationDisplayMetrics saved, SystemWindow current)
        {
            try
            {
                // We don't persist window titles; ApplicationName is our only persisted text signal.
            }
            catch { }

            // Use ApplicationName only as weak signal plus live window title
            string savedName = saved.ApplicationName ?? string.Empty;
            string currentTitle = current.Title ?? string.Empty;
            if (string.IsNullOrWhiteSpace(savedName) || string.IsNullOrWhiteSpace(currentTitle))
                return 0.0;

            savedName = savedName.ToLowerInvariant();
            currentTitle = currentTitle.ToLowerInvariant();
            if (currentTitle.Contains(savedName)) return 1.0; // strong signal (process name embedded)

            // Token overlap
            var separators = new char[] { ' ', '-', '_', '[', ']', '(', ')', '{', '}', ':', ';', ',', '.', '#', '\'', '"' };
            var aTokens = savedName.Split(separators, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            var bTokens = currentTitle.Split(separators, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            if (aTokens.Count == 0 || bTokens.Count == 0) return 0.0;
            var intersect = aTokens.Intersect(bTokens).Count();
            var union = aTokens.Union(bTokens).Count();
            double jaccard = union == 0 ? 0.0 : (double)intersect / union;
            if (jaccard > 0.8) return 0.9; // treat near perfect

            // Common prefix length ratio
            int prefix = 0;
            int limit = Math.Min(savedName.Length, currentTitle.Length);
            for (; prefix < limit; prefix++)
            {
                if (savedName[prefix] != currentTitle[prefix]) break;
            }
            double prefixRatio = (double)prefix / Math.Max(savedName.Length, 1);

            return Math.Max(jaccard, prefixRatio * 0.7);
        }

    }

}
