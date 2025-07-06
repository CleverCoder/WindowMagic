using System;
using System.Collections.Generic;
using System.Threading;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Models;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    internal static class StateDetector
    {
        // Increased stabilization delays for more reliable detection
        private const int StabilizationWaitInterval = 1200; // Increased from 800ms
        private const int DisplayPortAdditionalWait = 2000; // Increased from 1200ms

        public static void WaitForWindowStabilization(Action completeCallback, int additionalDelayInMs = 0)
        {
            var previousLocations = new Dictionary<IntPtr, RECT>();
            var currentLocations = new Dictionary<IntPtr, RECT>();
            bool isDisplayPortSetup = IsDisplayPortSetup();
            
            // Define timing parameters
            int checkIntervalMs = 800; // How often we check window positions
            int stableTimeRequiredMs = isDisplayPortSetup ? 2000 : 1500; // Time windows must be stable
            int displayPortWait = isDisplayPortSetup ? 1000 : 0; // Initial wait time
            
            const int maxWaitTimeMs = 12000; // Maximum time to wait before giving up
            var startTime = DateTime.Now;
            var lastMovementTime = DateTime.Now; // Track when windows last moved
            
            Log.Write("Time-based stabilization: {0} (windows must be stable for {1}ms, checking every {2}ms)",
                isDisplayPortSetup ? "DisplayPort" : "Standard", 
                stableTimeRequiredMs, checkIntervalMs);
            
            // Add initial delay for DisplayPort
            if (displayPortWait > 0)
            {
                Log.Write("DisplayPort setup detected, adding initial wait time of {0}ms", displayPortWait);
                Thread.Sleep(displayPortWait);
            }

            if (previousLocations.Count == 0)
            {
                var windows = WindowHelper.CaptureWindowsOfInterest();
                GetWindowLocations(previousLocations, windows);
            }

            while (true)
            {
                // Check for timeout to prevent infinite loops
                if ((DateTime.Now - startTime).TotalMilliseconds > maxWaitTimeMs)
                {
                    Log.Write("Window stabilization timed out after {0}ms, proceeding anyway", maxWaitTimeMs);
                    completeCallback();
                    break;
                }

                Thread.Sleep(checkIntervalMs); // Check windows at a consistent interval
                var windows = WindowHelper.CaptureWindowsOfInterest();
                GetWindowLocations(currentLocations, windows);

                if (DoLocationsMatch(previousLocations, currentLocations))
                {
                    // Windows are in the same position as last check
                    var timeSinceLastMovement = DateTime.Now - lastMovementTime;
                    Log.Write("Windows stable for {0}ms (need {1}ms)", 
                        (int)timeSinceLastMovement.TotalMilliseconds, stableTimeRequiredMs);
                    
                    if (timeSinceLastMovement.TotalMilliseconds >= stableTimeRequiredMs)
                    {
                        // Windows have been stable for the required amount of time
                        if (additionalDelayInMs > 0)
                        {
                            Log.Write("Adding requested additional delay of {0}ms", additionalDelayInMs);
                            Thread.Sleep(additionalDelayInMs);
                        }
                        
                        Log.Write("Windows stabilized after {0}ms", (DateTime.Now - startTime).TotalMilliseconds);
                        completeCallback();
                        break;
                    }
                }
                else
                {
                    // Window position has changed, reset the timer
                    lastMovementTime = DateTime.Now;
                    Log.Write("Window movement detected, resetting stability timer");
                }

                previousLocations.Clear();
                foreach (var currentLocation in currentLocations)
                {
                    previousLocations[currentLocation.Key] = currentLocation.Value;
                }
                currentLocations.Clear();
            }
        }

        private static void GetWindowLocations(Dictionary<IntPtr, RECT> placements, IEnumerable<SystemWindow> windows)
        {
            placements.Clear();
            foreach (var window in windows)
            {
                placements[window.HWnd] = window.Position;
            }
        }

        private static bool DoLocationsMatch(Dictionary<IntPtr, RECT> previous, Dictionary<IntPtr, RECT> current)
        {
            // If we have no previous locations, consider it a match to start the process
            if (previous.Count == 0)
                return true;

            // For DisplayPort setups, be more tolerant of missing windows during switches
            bool isDisplayPortSetup = IsDisplayPortSetup();
            int matchingWindows = 0;
            int totalRelevantWindows = 0;
            int changedWindowCount = 0;
            
            // Set an acceptable threshold for changed windows before considering full instability
            // For better efficiency when just a few windows are moving
            int maxChangedWindowsAllowed = isDisplayPortSetup ? 2 : 1;

            foreach (KeyValuePair<IntPtr, RECT> prevPlacement in previous)
            {
                totalRelevantWindows++;
                
                if (current.ContainsKey(prevPlacement.Key))
                {
                    var currentPlacement = current[prevPlacement.Key];
                    if (currentPlacement.Equals(prevPlacement.Value))
                    {
                        matchingWindows++;
                    }
                    else
                    {
                        // Count changed windows
                        changedWindowCount++;
                        
                        // Log which windows are still moving to help debug stability issues
                        Log.Write("Window {0} position changed: prev({1},{2},{3},{4}) -> cur({5},{6},{7},{8})", 
                            prevPlacement.Key,
                            prevPlacement.Value.Left, prevPlacement.Value.Top, 
                            prevPlacement.Value.Width, prevPlacement.Value.Height,
                            currentPlacement.Left, currentPlacement.Top,
                            currentPlacement.Width, currentPlacement.Height);
                    }
                }
                else
                {
                    // Any missing window means instability in normal window operations
                    // Different handling for display changes is managed by the PersistentWindowProcessor class
                    if (isDisplayPortSetup)
                    {
                        Log.Write("Window {0} missing during possible DisplayPort transition", prevPlacement.Key);
                    }
                    else
                    {
                        Log.Write("Window {0} missing, considering unstable", prevPlacement.Key);
                    }
                    changedWindowCount++;
                }
            }
            
            // Only consider windows stable if ALL windows are in the correct position
            // During normal operation (not display changes), we want accurate capture
            if (changedWindowCount > 0)
            {
                Log.Write("{0} out of {1} windows changed - windows not yet stable", 
                    changedWindowCount, totalRelevantWindows);
                return false; // Return unstable until all windows stop moving
            }

            // For DisplayPort setups, consider it stable if at least 90% of windows are in the right place
            if (isDisplayPortSetup && totalRelevantWindows > 0)
            {
                double stabilityRatio = (double)matchingWindows / totalRelevantWindows;
                bool isStable = stabilityRatio >= 0.9; // Increased from 0.8 for more reliability
                Log.Write("DisplayPort stability check: {0}/{1} windows stable ({2:P1}), threshold met: {3}", 
                    matchingWindows, totalRelevantWindows, stabilityRatio, isStable);
                return isStable;
            }

            // For non-DisplayPort setups, require exact matches for full stability
            // but allow for isolated window movements without declaring everything unstable
            bool allMatch = matchingWindows == totalRelevantWindows;
            Log.Write("Standard stability check: {0}/{1} windows stable, all match: {2}", 
                matchingWindows, totalRelevantWindows, allMatch);
            return allMatch;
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
