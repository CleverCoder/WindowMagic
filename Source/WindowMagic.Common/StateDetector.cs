using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Models;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    internal static class StateDetector
    {
        public static async Task WaitForWindowStabilizationAsync(
            int additionalDelayMs = 0,
            CancellationToken cancellationToken = default)
        {
            var windowTracker = new WindowPositionTracker();
            bool isDisplayPortSetup = IsDisplayPortSetup();
            int stableTimeRequiredMs = isDisplayPortSetup ? 2000 : 1500;

            // For multi-monitor setups, add additional time for display subsystem initialization
            int displaySubsystemDelayMs = isDisplayPortSetup ? 3000 : 1000;

            Log.Write("⏳ MONITOR STABILIZATION - Waiting for windows and monitors to stabilize: {0} setup (requiring {1}ms stability)",
                isDisplayPortSetup ? "DisplayPort" : "Standard", stableTimeRequiredMs);

            var startTime = DateTime.UtcNow;
            var lastMovementTime = DateTime.UtcNow;
            await windowTracker.CaptureCurrentStateAsync();

            while (!cancellationToken.IsCancellationRequested)
            {
                if ((DateTime.UtcNow - startTime).TotalMilliseconds > 15000) // Increased timeout for multi-monitor
                {
                    Log.Write("⚠️ STABILIZATION TIMEOUT - Stabilization timed out after 15000ms");
                    break;
                }

                await Task.Delay(800, cancellationToken);
                bool hasChanges = await windowTracker.HasChangesAsync();

                if (!hasChanges)
                {
                    var timeSinceLastMovement = DateTime.UtcNow - lastMovementTime;
                    if (timeSinceLastMovement.TotalMilliseconds >= stableTimeRequiredMs)
                    {
                        // For multi-monitor setups, verify display subsystem is ready
                        if (isDisplayPortSetup)
                        {
                            Log.Write("🔍 DISPLAY SUBSYSTEM CHECK - Windows stable, verifying display subsystem readiness...");
                            if (await IsDisplaySubsystemReady(cancellationToken))
                            {
                                Log.Write("✅ DISPLAY SUBSYSTEM READY - All displays and taskbars initialized");
                            }
                            else
                            {
                                Log.Write("⏳ DISPLAY SUBSYSTEM NOT READY - Waiting additional {0}ms for display subsystem", displaySubsystemDelayMs);
                                await Task.Delay(displaySubsystemDelayMs, cancellationToken);
                            }
                        }

                        if (additionalDelayMs > 0)
                        {
                            await Task.Delay(additionalDelayMs, cancellationToken);
                        }

                        Log.Write("✅ STABILIZATION COMPLETE - Windows stabilized after {0}ms",
                            (DateTime.UtcNow - startTime).TotalMilliseconds);
                        return;
                    }
                }
                else
                {
                    lastMovementTime = DateTime.UtcNow;
                    Log.Write("🔄 WINDOW MOVEMENT - Window movement detected, resetting stability timer");
                }
            }
        }

        /// <summary>
        /// Verifies that the display subsystem is ready by checking display configuration stability
        /// </summary>
        private static async Task<bool> IsDisplaySubsystemReady(CancellationToken cancellationToken)
        {
            try
            {
                var displays = Display.GetDisplays();
                if (displays.Count <= 1)
                {
                    return true; // Single monitor is always ready quickly
                }

                Log.Write("🔍 DISPLAY CONFIGURATION CHECK - Verifying display configuration stability...");

                // Check display configuration stability over a short period
                var initialDisplays = Display.GetDisplays();
                await Task.Delay(500, cancellationToken); // Wait 500ms
                var secondDisplays = Display.GetDisplays();

                // Compare display configurations
                if (!AreDisplayConfigurationsEqual(initialDisplays, secondDisplays))
                {
                    Log.Write("⏳ DISPLAY CONFIG UNSTABLE - Display configuration still changing");
                    return false;
                }

                // Additional check: Verify all displays have valid work areas
                bool allDisplaysValid = secondDisplays.All(d =>
                    d.ScreenWidth > 0 && d.ScreenHeight > 0 &&
                    !string.IsNullOrEmpty(d.DeviceName));

                if (!allDisplaysValid)
                {
                    Log.Write("⏳ DISPLAY INVALID - Some displays not properly initialized");
                    return false;
                }

                // For multi-monitor setups, ensure we can enumerate windows properly
                // This is a better indicator than taskbars since it tests the actual windowing system
                try
                {
                    var testWindows = SystemWindow.AllToplevelWindows.Take(5).ToList();
                    if (testWindows.Count == 0)
                    {
                        Log.Write("⏳ WINDOW ENUM FAILED - Cannot enumerate windows, system not ready");
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("⏳ WINDOW ENUM ERROR - Window enumeration failed: {0}", ex.Message);
                    return false;
                }

                Log.Write("✅ DISPLAY SUBSYSTEM READY - {0} displays stable and windowing system operational", displays.Count);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("⚠️ Error checking display subsystem readiness: {0}", ex.Message);
                return true; // Assume ready if we can't check
            }
        }

        /// <summary>
        /// Compare two display configurations for equality
        /// </summary>
        private static bool AreDisplayConfigurationsEqual(List<Display> config1, List<Display> config2)
        {
            if (config1.Count != config2.Count)
                return false;

            // Sort both lists by device name for consistent comparison
            var sorted1 = config1.OrderBy(d => d.DeviceName).ToList();
            var sorted2 = config2.OrderBy(d => d.DeviceName).ToList();

            for (int i = 0; i < sorted1.Count; i++)
            {
                var d1 = sorted1[i];
                var d2 = sorted2[i];

                if (d1.DeviceName != d2.DeviceName ||
                    d1.Left != d2.Left ||
                    d1.Top != d2.Top ||
                    d1.ScreenWidth != d2.ScreenWidth ||
                    d1.ScreenHeight != d2.ScreenHeight ||
                    d1.Flags != d2.Flags)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Efficient window position tracking with minimal allocations
        /// </summary>
        private class WindowPositionTracker
        {
            private Dictionary<IntPtr, WindowState> _previousStates = new();
            private Dictionary<IntPtr, WindowState> _currentStates = new();

            private struct WindowState
            {
                public RECT Position;
                public int ZOrder; // To detect Z-order changes (bringing to front)

                public WindowState(RECT position, int zOrder)
                {
                    Position = position;
                    ZOrder = zOrder;
                }

                public bool Equals(WindowState other)
                {
                    // Only consider position changes as "real" changes
                    // Z-order changes (focus) should not trigger layout capture
                    return Position.Equals(other.Position);
                }
            }

            public async Task CaptureCurrentStateAsync()
            {
                await Task.Run(() =>
                {
                    _previousStates.Clear();
                    var windows = WindowHelper.CaptureWindowsOfInterest().ToList();

                    for (int i = 0; i < windows.Count; i++)
                    {
                        var window = windows[i];
                        _previousStates[window.HWnd] = new WindowState(window.Position, i);
                    }
                });
            }

            public async Task<bool> HasChangesAsync()
            {
                return await Task.Run(() =>
                {
                    _currentStates.Clear();
                    var windows = WindowHelper.CaptureWindowsOfInterest().ToList();

                    for (int i = 0; i < windows.Count; i++)
                    {
                        var window = windows[i];
                        _currentStates[window.HWnd] = new WindowState(window.Position, i);
                    }

                    bool hasChanges = !AreStatesEqual(_previousStates, _currentStates);

                    // Filter out focus-only changes (Phase 7 from improvements)
                    if (hasChanges)
                    {
                        hasChanges = HasRealPositionChanges(_previousStates, _currentStates);
                    }

                    // Enhanced debugging to understand what's changing (only for real changes)
                    if (hasChanges)
                    {
                        Log.Write("🔍 REAL WINDOW CHANGES DETECTED:");
                        LogWindowChanges(_previousStates, _currentStates);
                    }

                    if (!hasChanges)
                    {
                        // Swap dictionaries to avoid reallocation
                        (_previousStates, _currentStates) = (_currentStates, _previousStates);
                    }
                    else
                    {
                        // Copy current to previous for next iteration
                        _previousStates.Clear();
                        foreach (var kvp in _currentStates)
                        {
                            _previousStates[kvp.Key] = kvp.Value;
                        }
                    }

                    return hasChanges;
                });
            }

            private static bool AreStatesEqual(
                Dictionary<IntPtr, WindowState> previous,
                Dictionary<IntPtr, WindowState> current)
            {
                if (previous.Count != current.Count) return false;

                foreach (var kvp in previous)
                {
                    if (!current.TryGetValue(kvp.Key, out var currentState) ||
                        !currentState.Equals(kvp.Value))
                    {
                        return false;
                    }
                }

                return true;
            }

            private static bool HasRealPositionChanges(
                Dictionary<IntPtr, WindowState> previous,
                Dictionary<IntPtr, WindowState> current)
            {
                foreach (var kvp in previous)
                {
                    if (!current.TryGetValue(kvp.Key, out var currentState))
                    {
                        // Window was removed
                        return true;
                    }

                    if (!currentState.Equals(kvp.Value))
                    {
                        // Position or size has changed
                        return true;
                    }
                }

                return false;
            }

            private static void LogWindowChanges(
                Dictionary<IntPtr, WindowState> previous,
                Dictionary<IntPtr, WindowState> current)
            {
                // Check for new/removed windows
                var previousHandles = previous.Keys.ToHashSet();
                var currentHandles = current.Keys.ToHashSet();

                var newWindows = currentHandles.Except(previousHandles).ToList();
                var removedWindows = previousHandles.Except(currentHandles).ToList();
                var commonWindows = currentHandles.Intersect(previousHandles).ToList();

                if (newWindows.Any())
                {
                    Log.Write($"  📌 NEW WINDOWS ({newWindows.Count}):");
                    foreach (var handle in newWindows.Take(5)) // Limit to 5 to avoid spam
                    {
                        try
                        {
                            var window = new SystemWindow(handle);
                            Log.Write($"    + {handle}: '{window.Title}' (Class: {window.ClassName})");
                        }
                        catch { Log.Write($"    + {handle}: <unable to get info>"); }
                    }
                }

                if (removedWindows.Any())
                {
                    Log.Write($"  📌 REMOVED WINDOWS ({removedWindows.Count}):");
                    foreach (var handle in removedWindows.Take(5))
                    {
                        Log.Write($"    - {handle}");
                    }
                }

                // Check for moved/resized windows (ignoring Z-order changes)
                var movedWindows = new List<string>();

                foreach (var handle in commonWindows)
                {
                    var prevState = previous[handle];
                    var currState = current[handle];

                    bool positionChanged = !prevState.Position.Equals(currState.Position);

                    if (positionChanged)
                    {
                        try
                        {
                            var window = new SystemWindow(handle);
                            var moveType = "";
                            if (prevState.Position.Left != currState.Position.Left || prevState.Position.Top != currState.Position.Top)
                                moveType += "MOVED ";
                            if (prevState.Position.Width != currState.Position.Width || prevState.Position.Height != currState.Position.Height)
                                moveType += "RESIZED ";

                            movedWindows.Add($"    ~ {handle}: '{window.Title}' {moveType}");
                            movedWindows.Add($"      FROM: {prevState.Position.Left},{prevState.Position.Top} {prevState.Position.Width}x{prevState.Position.Height}");
                            movedWindows.Add($"      TO:   {currState.Position.Left},{currState.Position.Top} {currState.Position.Width}x{currState.Position.Height}");
                        }
                        catch
                        {
                            movedWindows.Add($"    ~ {handle}: <position changed but can't get window info>");
                        }
                    }
                }

                if (movedWindows.Any())
                {
                    Log.Write($"  📌 MOVED/RESIZED WINDOWS ({movedWindows.Count / 3}):");
                    foreach (var line in movedWindows.Take(15)) // Limit output
                    {
                        Log.Write(line);
                    }
                }

                // Summary
                Log.Write($"  📊 SUMMARY: {newWindows.Count} new, {removedWindows.Count} removed, {movedWindows.Count / 3} moved/resized");
            }
        }

        public static bool IsDisplayPortSetupPublic()
        {
            return IsDisplayPortSetup();
        }

        private static bool IsDisplayPortSetup()
        {
            try
            {
                // Simplified DisplayPort detection with better heuristics
                var displays = Display.GetDisplays();
                int totalDisplays = displays.Count;

                // Quick path: if we have 3+ displays, assume modern setup that benefits from DisplayPort timing
                if (totalDisplays >= 3)
                {
                    Log.Write("Multi-monitor setup detected ({0} displays), using DisplayPort-optimized timing", totalDisplays);
                    return true;
                }

                // Check device names for DisplayPort indicators (only for 2 display setups)
                if (totalDisplays == 2)
                {
                    foreach (var display in displays)
                    {
                        if (display.DeviceName != null)
                        {
                            string deviceName = display.DeviceName.ToUpper();
                            if (deviceName.Contains("DP") || deviceName.Contains("DISPLAYPORT"))
                            {
                                Log.Write("DisplayPort monitor detected in 2-display setup: {0}", display.DeviceName);
                                return true;
                            }
                        }
                    }
                }

                // Default to fast timing for single monitor or undetected setups
                Log.Write("Standard display setup detected ({0} displays), using fast timing", totalDisplays);
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("Error detecting DisplayPort setup: {0}", ex.Message);
                return false; // Default to standard timing if detection fails
            }
        }
    }
}
