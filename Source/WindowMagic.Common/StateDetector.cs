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
        // Stabilization delays for DisplayPort and modern high-refresh displays
        private const int StabilizationWaitInterval = 2000; // Increased from 1000ms for DisplayPort
        private const int DisplayPortAdditionalWait = 3000; // Extra wait for DisplayPort EDID negotiation

        public static void WaitForWindowStabilization(Action completeCallback, int additionalDelayInMs = 0)
        {
            var previousLocations = new Dictionary<IntPtr, RECT>();
            var currentLocations = new Dictionary<IntPtr, RECT>();
            int stabilityChecks = 0;
            bool isDisplayPortSetup = IsDisplayPortSetup();
            
            // Adjust timing and requirements based on actual setup
            int stabilizationInterval = isDisplayPortSetup ? 2000 : 1000; // 1 second for standard, 2 for DisplayPort
            int requiredStabilityChecks = isDisplayPortSetup ? 5 : 3; // 3 for standard, 5 for DisplayPort
            int displayPortWait = isDisplayPortSetup ? 3000 : 0; // No extra wait for standard setups
            
            const int maxWaitTimeMs = 30000; // 30 second timeout to prevent infinite loops
            var startTime = DateTime.Now;
            var lastInstabilityTime = DateTime.Now;
            
            Log.Trace("Stabilization mode: {0} (interval: {1}ms, checks: {2}, initial wait: {3}ms)", 
                isDisplayPortSetup ? "DisplayPort" : "Standard", 
                stabilizationInterval, requiredStabilityChecks, displayPortWait);
            
            // Add extra delay for DisplayPort monitor detection
            if (displayPortWait > 0)
            {
                Log.Trace("DisplayPort setup detected, adding extra stabilization time");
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
                        // For DisplayPort A/B switches, add extra wait after achieving stability
                        // to ensure the switch operation is truly complete
                        if (isDisplayPortSetup)
                        {
                            var timeSinceLastInstability = DateTime.Now - lastInstabilityTime;
                            const int minStableTimeMs = 5000; // 5 seconds of stability for A/B switches
                            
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
                // Check if any displays are using DisplayPort by examining device names
                var displays = Display.GetDisplays();
                foreach (var display in displays)
                {
                    // DisplayPort monitors often have "DP" in their device path
                    if (display.DeviceName != null && 
                        (display.DeviceName.Contains("DP") || 
                         display.DeviceName.Contains("DisplayPort") ||
                         display.DeviceName.ToUpper().Contains("DP")))
                    {
                        Log.Trace("DisplayPort monitor detected: {0}", display.DeviceName);
                        return true;
                    }
                }
                
                // Get the current active display configuration to determine if we're actually using multiple monitors
                var currentMetrics = DesktopDisplayMetrics.AcquireMetrics();
                var activeDisplayCount = currentMetrics.Key.Split(',').Length;
                
                // Only assume DisplayPort if we're currently using 3+ monitors (not just have them available)
                if (activeDisplayCount >= 3)
                {
                    Log.Trace("Multi-monitor setup actively in use detected ({0} active displays), assuming DisplayPort", activeDisplayCount);
                    return true;
                }
                else if (displays.Count >= 3)
                {
                    Log.Trace("Multi-monitor setup available but only using {0} displays, using standard timing", activeDisplayCount);
                }
                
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
