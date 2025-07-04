using System;
using System.Collections.Generic;
using System.Threading;
using ManagedWinapi.Windows;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Models;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    internal static class StateDetector
    {
        // Optimized stabilization delays for modern high-refresh displays
        private const int StabilizationWaitInterval = 800; // Reduced from 2000ms
        private const int DisplayPortAdditionalWait = 1200; // Reduced from 3000ms for faster A/B switching

        public static void WaitForWindowStabilization(Action completeCallback, int additionalDelayInMs = 0)
        {
            var previousLocations = new Dictionary<IntPtr, RECT>();
            var currentLocations = new Dictionary<IntPtr, RECT>();
            int stabilityChecks = 0;
            bool isDisplayPortSetup = IsDisplayPortSetup();
            
            // Optimized timing for faster restoration
            int stabilizationInterval = isDisplayPortSetup ? 600 : 300; // Further reduced
            int requiredStabilityChecks = isDisplayPortSetup ? 2 : 1; // Minimum checks for speed
            int displayPortWait = isDisplayPortSetup ? 800 : 0; // Minimal initial wait
            
            const int maxWaitTimeMs = 8000; // Reduced from 15 seconds to 8 seconds
            var startTime = DateTime.Now;
            var lastInstabilityTime = DateTime.Now;
            
            Log.Trace("Fast stabilization mode: {0} (interval: {1}ms, checks: {2}, initial wait: {3}ms)", 
                isDisplayPortSetup ? "DisplayPort" : "Standard", 
                stabilizationInterval, requiredStabilityChecks, displayPortWait);
            
            // Add extra delay for DisplayPort monitor detection
            if (displayPortWait > 0)
            {
                Log.Trace("DisplayPort setup detected, adding minimal stabilization time");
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
                    Log.Error("Window stabilization timed out after {0}ms, proceeding anyway", maxWaitTimeMs);
                    completeCallback();
                    break;
                }

                Log.Trace("Windows not stable, waiting...");
                Thread.Sleep(stabilizationInterval); // Use dynamic interval
                var windows = WindowHelper.CaptureWindowsOfInterest();
                GetWindowLocations(currentLocations, windows);

                if (DoLocationsMatch(previousLocations, currentLocations))
                {
                    stabilityChecks++;
                    Log.Trace("Stability check {0}/{1}", stabilityChecks, requiredStabilityChecks);
                    
                    if (stabilityChecks >= requiredStabilityChecks)
                    {
                        // Minimal A/B switch wait time for faster response
                        if (isDisplayPortSetup)
                        {
                            var timeSinceLastInstability = DateTime.Now - lastInstabilityTime;
                            const int minStableTimeMs = 800; // Reduced from 2000ms for much faster A/B switching
                            
                            if (timeSinceLastInstability.TotalMilliseconds < minStableTimeMs)
                            {
                                Log.Trace("DisplayPort A/B switch: waiting {0}ms more for stability", 
                                    minStableTimeMs - (int)timeSinceLastInstability.TotalMilliseconds);
                                Thread.Sleep(minStableTimeMs - (int)timeSinceLastInstability.TotalMilliseconds);
                            }
                        }
                        
                        if (additionalDelayInMs > 0)
                        {
                            Thread.Sleep(additionalDelayInMs);
                        }
                        Log.Trace("Windows stabilized after {0}ms", (DateTime.Now - startTime).TotalMilliseconds);
                        completeCallback();
                        break;
                    }
                }
                else
                {
                    stabilityChecks = 0; // Reset counter if windows moved
                    lastInstabilityTime = DateTime.Now; // Track when instability was last detected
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
                        // Log which windows are still moving to help debug stability issues
                        Log.Trace("Window {0} position changed: prev({1},{2},{3},{4}) -> cur({5},{6},{7},{8})", 
                            prevPlacement.Key,
                            prevPlacement.Value.Left, prevPlacement.Value.Top, 
                            prevPlacement.Value.Width, prevPlacement.Value.Height,
                            currentPlacement.Left, currentPlacement.Top,
                            currentPlacement.Width, currentPlacement.Height);
                    }
                }
                else if (isDisplayPortSetup)
                {
                    // For DisplayPort setups, don't immediately fail if a window is missing
                    // It might be temporarily invisible during A/B switch transitions
                    Log.Trace("Window {0} missing during DisplayPort transition, continuing...", prevPlacement.Key);
                }
                else
                {
                    // For non-DisplayPort setups, missing windows mean instability
                    Log.Trace("Window {0} missing (non-DisplayPort setup), considering unstable", prevPlacement.Key);
                    return false;
                }
            }

            // For DisplayPort setups, consider it stable if at least 80% of windows are in the right place
            if (isDisplayPortSetup && totalRelevantWindows > 0)
            {
                double stabilityRatio = (double)matchingWindows / totalRelevantWindows;
                bool isStable = stabilityRatio >= 0.8;
                Log.Trace("DisplayPort stability check: {0}/{1} windows stable ({2:P1}), threshold met: {3}", 
                    matchingWindows, totalRelevantWindows, stabilityRatio, isStable);
                return isStable;
            }

            // For non-DisplayPort setups, require exact matches
            bool allMatch = matchingWindows == totalRelevantWindows;
            Log.Trace("Standard stability check: {0}/{1} windows stable, all match: {2}", 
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
                    Log.Trace("Multi-monitor setup detected ({0} displays), using DisplayPort-optimized timing", totalDisplays);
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
                                Log.Trace("DisplayPort monitor detected in 2-display setup: {0}", display.DeviceName);
                                return true;
                            }
                        }
                    }
                }
                
                // Default to fast timing for single monitor or undetected setups
                Log.Trace("Standard display setup detected ({0} displays), using fast timing", totalDisplays);
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("Error detecting DisplayPort setup: {0}", ex.Message);
                return false; // Default to standard timing if detection fails
            }
        }

    }
}
