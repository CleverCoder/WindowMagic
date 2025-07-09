using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    /// <summary>
    /// Comprehensive 5-phase display change monitor implementing ImprovementSuggestions.md
    /// Phase 0: Display-HW quiet (no more WM_DISPLAYCHANGE messages)
    /// Phase 1: QueryDisplayConfig identical twice
    /// Phase 2: Taskbars exist & bound
    /// Phase 3: DwmFlush succeeds
    /// Phase 4: Window position tracker stillness
    /// </summary>
    public class DisplayChangeMonitor : IDisposable
    {
        private NativeWindow _messageWindow;
        private bool _displayChangeInProgress;
        private DateTime _lastDisplayChangeTime;
        private System.Windows.Forms.Timer _phase0Timer;

        // Timing constants based on ImprovementSuggestions.md
        private const int BASE_DELAY = 1000;           // HDMI / single monitor
        private const int DP_DELAY = 3000;             // DP or 3+ monitors
        private const int MAX_STABILIZATION_TIMEOUT_MS = 20000; // Hard 20s deadline

        public event Action DisplayChangeStarted;
        public event Action<bool> DisplayStabilizationCompleted; // bool = timed out

        public bool IsDisplayChangeInProgress => _displayChangeInProgress;
        public DateTime LastDisplayChangeTime => _lastDisplayChangeTime;

        public DisplayChangeMonitor()
        {
            _messageWindow = new DisplayChangeMessageWindow(this);
            _phase0Timer = new System.Windows.Forms.Timer();
            _phase0Timer.Tick += OnPhase0Complete;
        }

        private void OnDisplayChangeMessage(string messageType, uint wParam = 0, string lParam = null)
        {
            Log.Write("🔄 PHASE 0 - Display hardware message received: {0}", messageType);

            // Filter WM_SETTINGCHANGE to only accept SPI_SETWORKAREA equivalent
            if (messageType == "WM_SETTINGCHANGE")
            {
                if (wParam != 0x2F && lParam != "intl") // Not SPI_SETWORKAREA related
                {
                    Log.Write("🔄 PHASE 0 - Ignoring non-display WM_SETTINGCHANGE message");
                    return;
                }
            }

            if (!_displayChangeInProgress)
            {
                _displayChangeInProgress = true;
                _lastDisplayChangeTime = DateTime.UtcNow;
                DisplayChangeStarted?.Invoke();
                Log.Write("🔄 MONITOR RECONFIGURATION - Phase 0 started (hardware message detection)");
            }
            else
            {
                // Reset the quiet period timer - more hardware changes coming
                _lastDisplayChangeTime = DateTime.UtcNow;
                Log.Write("🔄 PHASE 0 - Additional hardware change, resetting quiet timer");
            }

            // Set timer interval based on display setup
            bool isDisplayPortSetup = StateDetector.IsDisplayPortSetupPublic();
            int delay = isDisplayPortSetup ? DP_DELAY : BASE_DELAY;
            _phase0Timer.Interval = delay;

            // (Re)start the Phase 0 timer - waiting for hardware to go quiet
            _phase0Timer.Stop();
            _phase0Timer.Start();

            Log.Write("🔄 PHASE 0 - Timer set for {0}ms ({1} setup)", delay,
                isDisplayPortSetup ? "DisplayPort" : "Standard");
        }

        private async void OnPhase0Complete(object sender, EventArgs e)
        {
            _phase0Timer.Stop();

            if (!_displayChangeInProgress)
                return;

            var delay = _phase0Timer.Interval;
            Log.Write("✅ PHASE 0 COMPLETE - Display hardware quiet for {0}ms, starting stabilization phases", delay);

            // Start the comprehensive 5-phase stabilization process
            await RunStabilizationPhasesAsync();
        }

        private async Task RunStabilizationPhasesAsync()
        {
            var startTime = DateTime.UtcNow;
            bool timedOut = false;

            try
            {
                Log.Write("🔄 STABILIZATION - Starting 5-phase stabilization sequence");
                
                // Phase 1: QueryDisplayConfig identical twice
                try
                {
                    if (!await WaitForDisplayConfigStableAsync())
                    {
                        Log.Write("⚠️ PHASE 1 TIMEOUT - Display config did not stabilize");
                        timedOut = true;
                    }
                    else if ((DateTime.UtcNow - startTime).TotalMilliseconds > MAX_STABILIZATION_TIMEOUT_MS)
                    {
                        Log.Write("⚠️ HARD TIMEOUT - Exceeded {0}ms deadline after Phase 1", MAX_STABILIZATION_TIMEOUT_MS);
                        timedOut = true;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("❌ PHASE 1 EXCEPTION - Display config check failed: {0}", ex.Message);
                    timedOut = true;
                }

                // Phase 2: Taskbars exist & bound (if not timed out)
                if (!timedOut)
                {
                    try
                    {
                        if (!await WaitForTaskbarsReadyAsync())
                        {
                            Log.Write("⚠️ PHASE 2 TIMEOUT - Taskbars did not stabilize");
                            timedOut = true;
                        }
                        else if ((DateTime.UtcNow - startTime).TotalMilliseconds > MAX_STABILIZATION_TIMEOUT_MS)
                        {
                            Log.Write("⚠️ HARD TIMEOUT - Exceeded {0}ms deadline after Phase 2", MAX_STABILIZATION_TIMEOUT_MS);
                            timedOut = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write("❌ PHASE 2 EXCEPTION - Taskbar check failed: {0}", ex.Message);
                        timedOut = true;
                    }
                }

                // Phase 3: DwmFlush succeeds (if not timed out)
                if (!timedOut)
                {
                    try
                    {
                        if (!await WaitForDwmReadyAsync())
                        {
                            Log.Write("⚠️ PHASE 3 TIMEOUT - DWM did not become ready");
                            timedOut = true;
                        }
                        else if ((DateTime.UtcNow - startTime).TotalMilliseconds > MAX_STABILIZATION_TIMEOUT_MS)
                        {
                            Log.Write("⚠️ HARD TIMEOUT - Exceeded {0}ms deadline after Phase 3", MAX_STABILIZATION_TIMEOUT_MS);
                            timedOut = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write("❌ PHASE 3 EXCEPTION - DWM check failed: {0}", ex.Message);
                        timedOut = true;
                    }
                }

                // Phase 4: Window position tracker stillness (if not timed out)
                if (!timedOut)
                {
                    try
                    {
                        var remainingTime = MAX_STABILIZATION_TIMEOUT_MS - (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                        if (remainingTime > 1000) // Need at least 1s for window stabilization
                        {
                            if (!await WaitForWindowStillnessAsync(Math.Min(remainingTime, 5000)))
                            {
                                Log.Write("⚠️ PHASE 4 TIMEOUT - Windows did not become still");
                                timedOut = true;
                            }
                        }
                        else
                        {
                            Log.Write("⚠️ HARD TIMEOUT - Not enough time remaining for Phase 4");
                            timedOut = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write("❌ PHASE 4 EXCEPTION - Window stillness check failed: {0}", ex.Message);
                        timedOut = true;
                    }
                }

                var totalTime = (DateTime.UtcNow - startTime).TotalMilliseconds;
                if (timedOut)
                {
                    Log.Write("⚠️ STABILIZATION TIMEOUT - Completed with timeout after {0}ms, proceeding with restoration anyway", totalTime);
                }
                else
                {
                    Log.Write("✅ ALL PHASES COMPLETE - Display stabilization successful after {0}ms", totalTime);
                }
            }
            catch (Exception ex)
            {
                Log.Write("❌ STABILIZATION ERROR - Exception during stabilization phases: {0}", ex.Message);
                timedOut = true;
            }
            finally
            {
                _displayChangeInProgress = false;
                DisplayStabilizationCompleted?.Invoke(timedOut);
            }
        }

        // Phase 1: QueryDisplayConfig stability check
        private async Task<bool> WaitForDisplayConfigStableAsync()
        {
            Log.Write("🔍 PHASE 1 - Checking display configuration stability...");

            try
            {
                var snap1 = await GetDisplayConfigHashAsync();
                await Task.Delay(300);
                var snap2 = await GetDisplayConfigHashAsync();

                while (snap1 != snap2)
                {
                    Log.Write("⏳ PHASE 1 - Display topology still mutating, waiting...");
                    snap1 = snap2;
                    await Task.Delay(300);
                    snap2 = await GetDisplayConfigHashAsync();
                }

                Log.Write("✅ PHASE 1 COMPLETE - Display configuration stable");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ PHASE 1 ERROR - Exception during display config check: {0}", ex.Message);
                return false;
            }
        }

        private async Task<string> GetDisplayConfigHashAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    // Get buffer sizes
                    uint numPaths, numModes;
                    int result = User32.GetDisplayConfigBufferSizes(User32.QDC_ONLY_ACTIVE_PATHS, out numPaths, out numModes);

                    if (result != User32.ERROR_SUCCESS || numPaths == 0)
                    {
                        return "ERROR";
                    }

                    // Query display configuration
                    var paths = new User32.DISPLAYCONFIG_PATH_INFO[numPaths];
                    var modes = new User32.DISPLAYCONFIG_MODE_INFO[numModes];

                    result = User32.QueryDisplayConfig(
                        User32.QDC_ONLY_ACTIVE_PATHS,
                        ref numPaths,
                        paths,
                        ref numModes,
                        modes,
                        IntPtr.Zero);

                    if (result != User32.ERROR_SUCCESS)
                    {
                        return "ERROR";
                    }

                    // Build hash string: "{Left}:{Top}:{Width}:{Height}:{Primary}|..." for every path
                    var hash = string.Join("|", paths.Take((int)numPaths).Select(p =>
                        $"{p.sourceInfo.adapterId.LowPart}:{p.sourceInfo.id}:{p.targetInfo.id}:{p.targetInfo.outputTechnology}:{p.flags}"));

                    return hash;
                }
                catch
                {
                    return "ERROR";
                }
            });
        }

        // Phase 2: Taskbar readiness check
        private async Task<bool> WaitForTaskbarsReadyAsync()
        {
            Log.Write("🔍 PHASE 2 - Checking taskbar readiness...");

            try
            {
                for (int attempt = 0; attempt < 20; attempt++) // 5 seconds max (250ms * 20)
                {
                    if (await AreTaskbarsReadyAsync())
                    {
                        // Verify twice in a row (250ms apart)
                        await Task.Delay(250);
                        if (await AreTaskbarsReadyAsync())
                        {
                            Log.Write("✅ PHASE 2 COMPLETE - Taskbars ready and stable");
                            return true;
                        }
                    }

                    await Task.Delay(250);
                }

                Log.Write("⚠️ PHASE 2 TIMEOUT - Taskbars did not become ready within timeout");
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ PHASE 2 ERROR - Exception during taskbar check: {0}", ex.Message);
                return false;
            }
        }

        private async Task<bool> AreTaskbarsReadyAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    var displays = Display.GetDisplays();
                    var taskbars = new List<IntPtr>();

                    // Find primary taskbar
                    IntPtr hwnd = User32.FindWindow("Shell_TrayWnd", null);
                    if (hwnd != IntPtr.Zero)
                    {
                        taskbars.Add(hwnd);
                        Log.Write("🔍 PHASE 2 - Found primary taskbar: Shell_TrayWnd");
                    }

                    // Find secondary taskbars with safer enumeration
                    hwnd = IntPtr.Zero;
                    int attempts = 0;
                    const int MAX_ATTEMPTS = 10; // Prevent infinite loops

                    while (attempts < MAX_ATTEMPTS)
                    {
                        try
                        {
                            hwnd = User32.FindWindowEx(IntPtr.Zero, hwnd, "Shell_SecondaryTrayWnd", null);
                            if (hwnd != IntPtr.Zero)
                            {
                                taskbars.Add(hwnd);
                                Log.Write("🔍 PHASE 2 - Found secondary taskbar: Shell_SecondaryTrayWnd");
                                attempts++;
                            }
                            else
                            {
                                break; // No more windows found
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Write("⚠️ PHASE 2 - Error finding secondary taskbar: {0}", ex.Message);
                            break;
                        }
                    }

                    Log.Write("🔍 PHASE 2 - Found {0} taskbars for {1} displays", taskbars.Count, displays.Count);

                    // For 3-monitor setups, be more lenient - sometimes secondary taskbars take time to initialize
                    // or users might have disabled taskbars on secondary monitors
                    if (displays.Count >= 3)
                    {
                        // Require at least the primary taskbar for multi-monitor setups
                        if (taskbars.Count >= 1)
                        {
                            Log.Write("🔍 PHASE 2 - Multi-monitor setup: accepting {0} taskbars (primary found)", taskbars.Count);
                            return true;
                        }
                    }
                    else
                    {
                        // For single/dual monitor, require taskbars to match display count
                        if (taskbars.Count >= displays.Count)
                        {
                            return true;
                        }
                    }

                    return false;
                }
                catch (Exception ex)
                {
                    Log.Write("⚠️ PHASE 2 - Exception in taskbar detection: {0}", ex.Message);
                    // If taskbar detection fails, assume ready to prevent hanging
                    return true;
                }
            });
        }

        // Phase 3: DWM flush check
        private async Task<bool> WaitForDwmReadyAsync()
        {
            Log.Write("🔍 PHASE 3 - Checking DWM readiness...");

            try
            {
                await Task.Run(() =>
                {
                    DwmApi.DwmFlush(); // Blocks until DWM processes all queued commands
                });

                Log.Write("✅ PHASE 3 COMPLETE - DWM flush successful");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ PHASE 3 ERROR - DWM flush failed: {0}", ex.Message);
                return false;
            }
        }

        // Phase 4: Window stillness check
        private async Task<bool> WaitForWindowStillnessAsync(int timeoutMs)
        {
            Log.Write("🔍 PHASE 4 - Checking window stillness...");

            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                {
                    await StateDetector.WaitForWindowStabilizationAsync(0, cts.Token);
                    Log.Write("✅ PHASE 4 COMPLETE - Window stillness achieved");
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                Log.Write("⚠️ PHASE 4 TIMEOUT - Window stillness not achieved in {0}ms", timeoutMs);
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ PHASE 4 ERROR - Exception during window stillness check: {0}", ex.Message);
                return false;
            }
        }

        public void Dispose()
        {
            _phase0Timer?.Dispose();
            _messageWindow?.DestroyHandle();
        }

        private class DisplayChangeMessageWindow : NativeWindow
        {
            private readonly DisplayChangeMonitor _monitor;

            public DisplayChangeMessageWindow(DisplayChangeMonitor monitor)
            {
                _monitor = monitor;
                CreateHandle(new CreateParams()
                {
                    Caption = "WindowMagic Display Change Monitor",
                    Style = 0,
                    ExStyle = 0,
                    ClassStyle = 0,
                    X = 0, Y = 0, Width = 0, Height = 0,
                    Parent = IntPtr.Zero
                });
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case (int)WindowsMessage.DISPLAYCHANGE:
                        _monitor.OnDisplayChangeMessage("WM_DISPLAYCHANGE");
                        break;
                    case (int)WindowsMessage.SETTINGCHANGE:
                        var lParam = m.LParam != IntPtr.Zero ? Marshal.PtrToStringAnsi(m.LParam) : null;
                        _monitor.OnDisplayChangeMessage("WM_SETTINGCHANGE", (uint)m.WParam, lParam);
                        break;
                    case 0x02E0: // WM_DPICHANGED
                        _monitor.OnDisplayChangeMessage("WM_DPICHANGED");
                        break;
                }

                base.WndProc(ref m);
            }
        }
    }
}
