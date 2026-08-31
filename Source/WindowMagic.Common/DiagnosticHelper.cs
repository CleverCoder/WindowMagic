using System;
using System.Collections.Generic;
using System.Linq;
using WindowMagic.Common.Models;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    public static class DiagnosticHelper
    {
        public static void LogDisplayConfiguration()
        {
            try
            {
                var metrics = DesktopDisplayMetrics.Capture();
                Log.Debug("=== Current Display Configuration ===");
                Log.Debug("Coordinate-based Key: {0}", metrics.Key);
                
                // Test the new stable display key
                var stableKey = DesktopDisplayMetrics.BuildStableDisplayKey();
                if (stableKey != null)
                {
                    Log.Write("🔑 Stable Display Key: {0}", stableKey);
                    Log.Write("🔍 Key comparison - Coordinate vs Stable: {0}", 
                        metrics.Key == stableKey ? "IDENTICAL" : "DIFFERENT");
                }
                else
                {
                    Log.Write("⚠️ Stable display key generation failed, using coordinate-based key");
                }
                
                Log.Write("Number of Displays: {0}", metrics.NumberOfDisplays);
                
                var displays = Display.GetDisplays();
                for (int i = 0; i < displays.Count; i++)
                {
                    var display = displays[i];
                    Log.Write("Display {0}: {1}x{2} at ({3},{4}) - Device: {5} - Flags: {6}", 
                        i, 
                        display.ScreenWidth, 
                        display.ScreenHeight,
                        display.Left,
                        display.Top,
                        display.DeviceName,
                        display.Flags);
                    
                    // Enhanced DisplayPort detection logging
                    bool isLikelyDisplayPort = display.DeviceName != null && 
                        (display.DeviceName.Contains("DP") || 
                         display.DeviceName.Contains("DisplayPort") ||
                         display.DeviceName.ToUpper().Contains("DP"));
                    
                    if (isLikelyDisplayPort)
                    {
                        Log.Write("  -> Likely DisplayPort monitor detected");
                    }
                }
                
                // Log DisplayPort detection status
                Log.Write("DisplayPort setup detected: {0}", StateDetector.IsDisplayPortSetupPublic());
                Log.Write("=====================================");
            }
            catch (Exception ex)
            {
                Log.Write("Error logging display configuration: {0}", ex.ToString());
            }
        }

        public static void LogCurrentWindows()
        {
            try
            {
                Log.Write("=== Current Windows of Interest ===");
                var windows = WindowHelper.CaptureWindowsOfInterest();
                int count = 0;
                foreach (var window in windows)
                {
                    count++;
                    Log.Write("Window {0}: {1} - {2} ({3}x{4}) at ({5},{6})", 
                        count,
                        window.Process.ProcessName,
                        window.Title,
                        window.Position.Width,
                        window.Position.Height,
                        window.Position.Left,
                        window.Position.Top);
                }
                Log.Write("Total windows tracked: {0}", count);
                Log.Write("==================================");
            }
            catch (Exception ex)
            {
                Log.Write("Error logging current windows: {0}", ex.ToString());
            }
        }

        public static void LogSavedLayouts(Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>> monitorApplications)
        {
            try
            {
                Log.Write("=== Saved Window Layouts ===");
                foreach (var displayConfig in monitorApplications)
                {
                    Log.Write("Display Config: {0}", displayConfig.Key);
                    Log.Write("  Saved windows: {0}", displayConfig.Value.Count);
                    
                    foreach (var app in displayConfig.Value.Take(5)) // Show first 5 windows
                    {
                        Log.Write("    {0}: {1} ({2}x{3}) at ({4},{5})",
                            string.IsNullOrEmpty(app.Value.ApplicationName) ? "(no-name)" : app.Value.ApplicationName,
                            app.Key,
                            app.Value.ScreenPosition.Width,
                            app.Value.ScreenPosition.Height,
                            app.Value.ScreenPosition.Left,
                            app.Value.ScreenPosition.Top);
                    }
                    
                    if (displayConfig.Value.Count > 5)
                    {
                        Log.Write("    ... and {0} more windows", displayConfig.Value.Count - 5);
                    }
                }
                Log.Write("============================");
            }
            catch (Exception ex)
            {
                Log.Write("Error logging saved layouts: {0}", ex.ToString());
            }
        }

        public static string FindSimilarDisplayConfiguration(Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>> monitorApplications, DesktopDisplayMetrics currentConfig, int tolerance = 50)
        {
            foreach (var savedConfig in monitorApplications.Keys)
            {
                // Quick exact match first
                if (NormalizeForSimilarity(savedConfig) == NormalizeForSimilarity(currentConfig.Key))
                    return savedConfig;
            }

            // If no exact match, try to find a similar configuration
            foreach (var savedConfigKey in monitorApplications.Keys)
            {
                try
                {
                    // Parse the saved config and compare with tolerance
                    if (IsConfigurationSimilar(NormalizeForSimilarity(savedConfigKey), NormalizeForSimilarity(currentConfig.Key), tolerance))
                    {
                        Log.Write("Found similar display configuration: {0} matches {1} (within tolerance)", currentConfig.Key, savedConfigKey);
                        return savedConfigKey;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Error comparing configurations: {0}", ex.Message);
                }
            }

            return null; // No similar configuration found
        }

        private static string NormalizeForSimilarity(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;
            var sep = "||";
            var idx = key.IndexOf(sep, StringComparison.Ordinal);
            if (idx >= 0)
            {
                // Return the part after the separator which is the coordinate layout signature
                return key.Substring(idx + sep.Length).Trim();
            }
            return key;
        }

        private static bool IsConfigurationSimilar(string savedConfig, string currentConfig, int tolerance)
        {
            // Parse display configurations and compare with tolerance
            // Example: "[Pos:-3840x26 Res:3072x1728],[Pos:0x0 Res:3072x1728]"
            
            var savedParts = savedConfig.Split(',');
            var currentParts = currentConfig.Split(',');
            
            if (savedParts.Length != currentParts.Length)
                return false;

            for (int i = 0; i < savedParts.Length; i++)
            {
                if (!AreDisplayPartsSimilar(savedParts[i].Trim(), currentParts[i].Trim(), tolerance))
                    return false;
            }

            return true;
        }

        private static bool AreDisplayPartsSimilar(string savedPart, string currentPart, int tolerance)
        {
            // Parse "[Pos:-3840x26 Res:3072x1728]" format
            try
            {
                var savedPos = ExtractPosition(savedPart);
                var currentPos = ExtractPosition(currentPart);
                var savedRes = ExtractResolution(savedPart);
                var currentRes = ExtractResolution(currentPart);

                // Resolution must match exactly
                if (savedRes.Item1 != currentRes.Item1 || savedRes.Item2 != currentRes.Item2)
                    return false;

                // Position can have tolerance
                return Math.Abs((int)(savedPos.Item1 - currentPos.Item1)) <= tolerance && 
                       Math.Abs((int)(savedPos.Item2 - currentPos.Item2)) <= tolerance;
            }
            catch
            {
                return false;
            }
        }

        private static Tuple<int, int> ExtractPosition(string displayPart)
        {
            var posStart = displayPart.IndexOf("Pos:", StringComparison.Ordinal) + 4;
            var posEnd = displayPart.IndexOf(" Res:", StringComparison.Ordinal);
            var posStr = displayPart.Substring(posStart, posEnd - posStart);
            var parts = posStr.Split('x');
            return Tuple.Create(int.Parse(parts[0]), int.Parse(parts[1]));
        }

        private static Tuple<int, int> ExtractResolution(string displayPart)
        {
            var resStart = displayPart.IndexOf("Res:", StringComparison.Ordinal) + 4;
            var resEnd = displayPart.IndexOf("]", StringComparison.Ordinal);
            var resStr = displayPart.Substring(resStart, resEnd - resStart);
            var parts = resStr.Split('x');
            return Tuple.Create(int.Parse(parts[0]), int.Parse(parts[1]));
        }
    }
}
