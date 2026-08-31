using System.Collections.Generic;
using System.Linq;
using System;
using WindowMagic.Common.WinApiBridge;
using WindowMagic.Common.Diagnostics;

namespace WindowMagic.Common.Models
{
    public class DesktopDisplayMetrics
    {
        // Safety flag: disable stable keys if display corruption is detected
        private static bool _useCoordinateKeysOnly = false;
    // One-time explanatory log guard for stable key fallback context
    private static bool _loggedStableKeyFallbackExplanation = false;
        
        // Cache stable key to avoid regenerating it repeatedly during window movements
        private static string _cachedStableKey = null;
        private static DateTime _lastKeyGeneration = DateTime.MinValue;
        private static readonly TimeSpan _keyRecalculationInterval = TimeSpan.FromSeconds(30);
        
        public static DesktopDisplayMetrics AcquireMetrics()
        {
            DesktopDisplayMetrics metrics = new DesktopDisplayMetrics();

            var displays = Display.GetDisplays();
            int displayId = 0;
            foreach (var display in displays)
            {
                metrics.SetMonitor(displayId++, display);
            }
            return metrics;
        }

        /// <summary>
        /// Builds a coordinate-based layout signature for the current desktop using monitor positions
        /// and resolutions. Order is deterministic (Left then Top) so different arrangements produce
        /// different signatures even when the same physical monitors are present.
        /// Example: "[Pos:-3840x0 Res:1920x1080],[Pos:0x0 Res:2560x1440],[Pos:2560x0 Res:1920x1080]"
        /// </summary>
        internal static string BuildCoordinateLayoutKey()
        {
            try
            {
                var displays = Display.GetDisplays();
                var segments = displays
                    .OrderBy(d => d.Left)
                    .ThenBy(d => d.Top)
                    .Select(d => $"[Pos:{d.Left}x{d.Top} Res:{d.ScreenWidth}x{d.ScreenHeight}]");
                return string.Join(",", segments);
            }
            catch (Exception ex)
            {
                Log.Info("\u26a0\ufe0f Error building coordinate layout key: {0}", ex.Message);
                return string.Empty;
            }
        }

        /// <summary>
        /// Build a stable display key based on physical monitor identities instead of screen coordinates.
        /// This prevents the key from changing when monitors have small coordinate shifts after hot-plugging.
        /// </summary>
        internal static string BuildStableDisplayKey()
        {
            try
            {
                Log.Info("🔑 Building stable display key using DisplayConfig API...");
                const uint Flags = User32.QDC_ONLY_ACTIVE_PATHS;

                User32.GetDisplayConfigBufferSizes(Flags, out uint numPaths, out uint numModes);
                Log.Debug("🔑 DisplayConfig buffer sizes: {0} paths, {1} modes", numPaths, numModes);

                // Validate buffer sizes to prevent heap corruption
                if (numPaths == 0 || numModes == 0 || numPaths > 100 || numModes > 200)
                {
                    Log.Info("🚨 Suspicious buffer sizes, falling back to coordinate-based key");
                    return null;
                }

                var paths = new User32.DISPLAYCONFIG_PATH_INFO[numPaths];
                var modes = new User32.DISPLAYCONFIG_MODE_INFO[numModes];

                // Make copies to prevent the API from modifying our values unexpectedly
                uint pathCount = numPaths;
                uint modeCount = numModes;

                int result = User32.QueryDisplayConfig(Flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);

                if (result != User32.ERROR_SUCCESS)
                {
                    Log.Info("❌ QueryDisplayConfig failed with error: {0}, falling back to coordinate-based key", result);
                    return null; // Fall back to coordinate-based key
                }

                // Validate that the API didn't return more data than we allocated
                if (pathCount > numPaths || modeCount > numModes)
                {
                    Log.Info("🚨 QueryDisplayConfig returned more data than allocated: {0}/{1} paths, {2}/{3} modes", 
                        pathCount, numPaths, modeCount, numModes);
                    return null;
                }

                Log.Info("✅ QueryDisplayConfig succeeded, processing {0} display paths", pathCount);

                // Build stable key parts with robust logic; if all resolutions are fallback, return null
                var partList = new List<string>();
                int fallbackUsedCount = 0;
                var fallbackReasons = new List<string>();
                for (int i = 0; i < pathCount; i++)
                {
                    var p = paths[i];
                    if (!p.targetInfo.targetAvailable)
                        continue;

                    try
                    {
                        uint width = 1920, height = 1080; // Fallback default (only used if we can't get source or target mode)
                        bool foundValidResolution = false;
                        string failReason = null;

                        Log.Debug("🔍 Path info: SourceId={0}, ModeIdx={1}, AdapterId={2:X}:{3:X}",
                            p.sourceInfo.id, p.sourceInfo.modeInfoIdx,
                            p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart);

                        // First try: index
                        if (p.sourceInfo.modeInfoIdx != User32.USER32_MODE_IDX_INVALID && p.sourceInfo.modeInfoIdx < modeCount)
                        {
                            var m = modes[p.sourceInfo.modeInfoIdx];
                            if (m.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                            {
                                if (m.modeInfo.sourceMode.width > 0 && m.modeInfo.sourceMode.height > 0 &&
                                    m.modeInfo.sourceMode.width <= 32768 && m.modeInfo.sourceMode.height <= 32768)
                                {
                                    width = m.modeInfo.sourceMode.width;
                                    height = m.modeInfo.sourceMode.height;
                                    foundValidResolution = true;
                                    Log.Debug("🔑 Using mode index {0}: {1}x{2}", p.sourceInfo.modeInfoIdx, width, height);
                                }
                            }
                        }

                        // Second try: search all modes for matching SOURCE entry (sometimes modeInfoIdx is invalid or points to TARGET)
                        if (!foundValidResolution)
                        {
                            for (int j = 0; j < modeCount; j++)
                            {
                                var mode = modes[j];
                                if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE &&
                                    mode.id == p.sourceInfo.id &&
                                    mode.adapterId.LowPart == p.sourceInfo.adapterId.LowPart &&
                                    mode.adapterId.HighPart == p.sourceInfo.adapterId.HighPart)
                                {
                                    if (mode.modeInfo.sourceMode.width > 0 && mode.modeInfo.sourceMode.height > 0 &&
                                        mode.modeInfo.sourceMode.width <= 32768 && mode.modeInfo.sourceMode.height <= 32768)
                                    {
                                        width = mode.modeInfo.sourceMode.width;
                                        height = mode.modeInfo.sourceMode.height;
                                        foundValidResolution = true;
                                        Log.Debug("🔑 Found via search: {0}x{1}", width, height);
                                    }
                                    break;
                                }
                            }
                            if (!foundValidResolution)
                            {
                                failReason = "no SOURCE mode match";
                            }
                        }

                        // Third try: if still missing, look at TARGET mode's activeSize (gives timing even if SOURCE missing)
                        if (!foundValidResolution && p.targetInfo.modeInfoIdx != User32.USER32_MODE_IDX_INVALID && p.targetInfo.modeInfoIdx < modeCount)
                        {
                            var mt = modes[p.targetInfo.modeInfoIdx];
                            if (mt.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                            {
                                var sig = mt.modeInfo.targetMode.targetVideoSignalInfo.activeSize;
                                if (sig.cx > 0 && sig.cx <= 32768 && sig.cy > 0 && sig.cy <= 32768)
                                {
                                    width = sig.cx; height = sig.cy;
                                    foundValidResolution = true;
                                    Log.Debug("🔑 Using TARGET mode activeSize {0}x{1}", width, height);
                                }
                                else if (failReason == null)
                                {
                                    failReason = "invalid TARGET activeSize";
                                }
                            }
                            else if (failReason == null)
                            {
                                failReason = "TARGET modeInfoIdx not TARGET";
                            }
                        }

                        if (!foundValidResolution && failReason == null)
                        {
                            failReason = "unresolved (index + search + target)";
                        }

                        if (!foundValidResolution)
                        {
                            fallbackUsedCount++;
                            var rsn = failReason ?? "unknown";
                            fallbackReasons.Add(string.Format("{0:X}:{1:X}:{2}({3})", p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart, p.sourceInfo.id, rsn));
                            Log.Debug("⚠️ (fallback) No valid resolution for adapter {0:X}:{1:X} source {2} reason={3}; using fallback {4}x{5}",
                                p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart, p.sourceInfo.id, rsn, width, height);
                        }

                        var pathKey = $"{p.sourceInfo.adapterId.HighPart:X}:{p.sourceInfo.adapterId.LowPart:X}:{p.sourceInfo.id}:{p.targetInfo.id}:{width}x{height}";
                        Log.Debug("🔑 Path key: {0}", pathKey);
                        if (!string.IsNullOrWhiteSpace(pathKey))
                            partList.Add(pathKey);
                    }
                    catch (Exception ex)
                    {
                        Log.Info("🚨 Error processing display path: {0}, using fallback entry", ex.Message);
                        fallbackUsedCount++;
                        partList.Add("0:0:0:0:1920x1080");
                    }
                }

                if (partList.Count == 0)
                {
                    Log.Info("❌ No valid display paths found for stable key; falling back to coordinate-based key");
                    return null;
                }

                // If every path used fallback, consider stable key unreliable for this cycle
                if (fallbackUsedCount == partList.Count)
                {
                    // Summarize reasons once at INFO level to avoid noisy per-path warnings
                    string reasonSummary = string.Join(", ", fallbackReasons.Take(6));
                    if (fallbackReasons.Count > 6) reasonSummary += ", +" + (fallbackReasons.Count - 6) + " more";
                    Log.Info("⚠️ All {0} display paths used fallback resolutions (reasons: {1}); treating stable key as unreliable", partList.Count, reasonSummary);
                    if (!_loggedStableKeyFallbackExplanation)
                    {
                        Log.Info("ℹ️ Context: Windows didn't expose usable SOURCE or TARGET mode sizes yet (common right after plug/unplug, wake, or with virtual/indirect displays). Using coordinate-based key temporarily; will retry and auto-promote to stable key once real modes appear.");
                        _loggedStableKeyFallbackExplanation = true;
                    }
                    return null;
                }

                var stableKey = string.Join("|", partList.OrderBy(s => s));
                Log.Info("🔑 Final stable display key: {0}", stableKey);
                return stableKey;
            }
            catch (Exception ex)
            {
                Log.Info("❌ Error building stable display key: {0}, falling back to coordinate-based key", ex.Message);
                return null; // Fall back to coordinate-based key
            }
        }

    // Removed old GetResolution helper as it relied on outdated interop fields.

        /// <summary>
        /// Captures current display metrics using stable physical identities instead of coordinates.
        /// This is the new preferred method that prevents "Unknown display configuration" issues.
        /// </summary>
        internal static DesktopDisplayMetrics Capture()
        {
            Log.Debug("🔍 DesktopDisplayMetrics.Capture() called, _useCoordinateKeysOnly = {0}", _useCoordinateKeysOnly);
            
            // Safety: If display corruption was detected previously, use coordinate-based keys only
            if (_useCoordinateKeysOnly)
            {
                Log.Debug("🚨 Using coordinate-based keys due to previous display corruption detection");
                return AcquireMetrics();
            }
            
            try
            {
                // Check if we can use cached key to avoid unnecessary regeneration
                bool shouldRegenerateKey = _cachedStableKey == null || 
                                         (DateTime.Now - _lastKeyGeneration) > _keyRecalculationInterval;
                
                string stableKey;
                if (shouldRegenerateKey)
                {
                    Log.Debug("🔑 Building stable display key (cache expired or missing)...");
                    stableKey = BuildStableDisplayKey();
                    
                    if (!string.IsNullOrEmpty(stableKey))
                    {
                        // Only log at INFO level if the key actually changed
                        if (_cachedStableKey != stableKey)
                        {
                            Log.Info("📊 Display configuration changed, new stable key: {0}", stableKey);
                        }
                        else
                        {
                            Log.Debug("📊 Generated stable key (unchanged): {0}", stableKey);
                        }
                        
                        _cachedStableKey = stableKey;
                        _lastKeyGeneration = DateTime.Now;
                    }
                }
                else
                {
                    stableKey = _cachedStableKey;
                    Log.Debug("📊 Using cached stable key: {0}", stableKey);
                }
                
                if (!string.IsNullOrEmpty(stableKey))
                {
                    // Compose composite key: physical identity + coordinate layout signature
                    string layoutKey = BuildCoordinateLayoutKey();
                    var metrics = new DesktopDisplayMetrics();
                    metrics.key = string.IsNullOrEmpty(layoutKey) ? stableKey : ($"{stableKey} || {layoutKey}");

                    // Populate monitor info
                    var displays = Display.GetDisplays();
                    int displayId = 0;
                    foreach (var display in displays)
                    {
                        metrics.monitorResolutions[displayId++] = display;
                    }

                    return metrics;
                }
                else
                {
                    Log.Info("🔑 Stable key not available, falling back to coordinate-based key");
                    return AcquireMetrics();
                }
            }
            catch (ArgumentOutOfRangeException ex)
            {
                Log.Info("🚨 CRITICAL ERROR - Array bounds exception in Capture(): {0}", ex.Message);
                Log.Info("🚨 Enabling coordinate-only mode to prevent future crashes");
                _useCoordinateKeysOnly = true;  // Disable stable keys to prevent future crashes
                return AcquireMetrics();
            }
            catch (Exception ex)
            {
                Log.Info("🚨 Error in Capture(), falling back to coordinate-based key: {0}", ex.Message);
                // If we get repeated exceptions, disable stable keys
                if (ex.Message.Contains("corrupt") || ex.Message.Contains("Invalid") || ex.Message.Contains("range"))
                {
                    Log.Info("🚨 Suspected display corruption, enabling coordinate-only mode");
                    _useCoordinateKeysOnly = true;
                }
                return AcquireMetrics();
            }
        }

        /// <summary>
        /// Invalidates the cached stable key, forcing regeneration on next Capture() call.
        /// Should be called when display configuration changes are detected.
        /// </summary>
        internal static void InvalidateCache()
        {
            Log.Debug("🔄 Invalidating stable key cache due to display configuration change");
            _cachedStableKey = null;
            _lastKeyGeneration = DateTime.MinValue;
        }

        private Dictionary<int, Display> monitorResolutions = new Dictionary<int, Display>();

        public int NumberOfDisplays { get { return monitorResolutions.Count; } }

        public void SetMonitor(int id, Display display)
        {
            if (!monitorResolutions.ContainsKey(id) ||
                monitorResolutions[id].ScreenWidth != display.ScreenWidth ||
                monitorResolutions[id].ScreenHeight != display.ScreenHeight)
            {
                monitorResolutions[id] = display;
                BuildKey();
            }
        }

        private void BuildKey()
        {
            List<string> keySegments = new List<string>();
            // Sort by position and resolution instead of device name to handle GPU driver reassignments
            foreach (var entry in monitorResolutions.OrderBy(row => row.Value.Left).ThenBy(row => row.Value.Top))
            {
                // Use position and resolution only, ignore device name for better stability
                keySegments.Add(string.Format("[Pos:{0}x{1} Res:{2}x{3}]",
                    entry.Value.Left, entry.Value.Top, entry.Value.ScreenWidth, entry.Value.ScreenHeight));
            }
            key = string.Join(",", keySegments);
        }

        private string key;
        public string Key
        {
            get
            {
                return key;
            }
        }

        public override bool Equals(object obj)
        {
            var other = obj as DesktopDisplayMetrics;
            if (other == null)
            {
                return false;
            }
            return this.Key == other.key;
        }

        public override int GetHashCode()
        {
            return key.GetHashCode();
        }

        public int GetHashCode(DesktopDisplayMetrics obj)
        {
            return obj.key.GetHashCode();
        }
    }
}
