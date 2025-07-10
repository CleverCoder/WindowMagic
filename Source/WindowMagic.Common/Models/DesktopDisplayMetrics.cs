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

                // Each path → GPU-LUID + source-id + target-id + resolution
                var parts = paths.Take((int)numPaths).Select(p =>
                {
                    try
                    {
                        // Find the corresponding source mode for resolution
                        uint width = 1920, height = 1080; // Default fallback
                        bool foundValidResolution = false;
                        
                        Log.Debug("🔍 Path info: SourceId={0}, ModeIdx={1}, AdapterId={2:X}:{3:X}", 
                            p.sourceInfo.id, p.sourceInfo.modeInfoIdx, 
                            p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart);
                        
                        // Log all modes for debugging
                        Log.Debug("🔍 Available modes (count={0}):", modeCount);
                        for (int i = 0; i < modeCount; i++)
                        {
                            var mode = modes[i];
                            Log.Debug("🔍   Mode[{0}]: Type={1}, Id={2}, Adapter={3:X}:{4:X}", 
                                i, mode.infoType, mode.id, mode.adapterId.HighPart, mode.adapterId.LowPart);
                            if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                            {
                                Log.Debug("🔍     Source: {0}x{1}", mode.modeInfo.sourceMode.width, mode.modeInfo.sourceMode.height);
                            }
                        }
                        
                        // First try: Use the mode index if available
                        if (p.sourceInfo.modeInfoIdx != User32.USER32_MODE_IDX_INVALID &&
                            p.sourceInfo.modeInfoIdx < modeCount)
                        {
                            var mode = modes[p.sourceInfo.modeInfoIdx];
                            if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                            {
                                if (mode.modeInfo.sourceMode.width > 0 && mode.modeInfo.sourceMode.height > 0 && 
                                    mode.modeInfo.sourceMode.width <= 32768 && mode.modeInfo.sourceMode.height <= 32768)
                                {
                                    width = mode.modeInfo.sourceMode.width;
                                    height = mode.modeInfo.sourceMode.height;
                                    foundValidResolution = true;
                                    Log.Write("� Found resolution via mode index {0}: {1}x{2}", 
                                        p.sourceInfo.modeInfoIdx, width, height);
                                }
                            }
                        }
                        
                        // Second try: Search through all modes for matching source
                        if (!foundValidResolution)
                        {
                            foreach (var mode in modes)
                            {
                                try
                                {
                                    // Check if mode type is valid before accessing union data
                                    if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE &&
                                        mode.id == p.sourceInfo.id &&
                                        mode.adapterId.LowPart == p.sourceInfo.adapterId.LowPart &&
                                        mode.adapterId.HighPart == p.sourceInfo.adapterId.HighPart)
                                    {
                                        // Validate resolution values to prevent corrupted data
                                        if (mode.modeInfo.sourceMode.width > 0 && mode.modeInfo.sourceMode.height > 0 && 
                                            mode.modeInfo.sourceMode.width <= 32768 && mode.modeInfo.sourceMode.height <= 32768)
                                        {
                                            width = mode.modeInfo.sourceMode.width;
                                            height = mode.modeInfo.sourceMode.height;
                                            foundValidResolution = true;
                                            Log.Debug("🔑 Found resolution via search for adapter {0:X}:{1:X} source {2}: {3}x{4}", 
                                                p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart, p.sourceInfo.id, width, height);
                                        }
                                        break;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Log.Debug("⚠️ Error accessing mode data: {0}", ex.Message);
                                    // Continue to next mode
                                }
                            }
                        }
                        
                        if (!foundValidResolution)
                        {
                            Log.Info("⚠️ No valid resolution found for adapter {0:X}:{1:X} source {2}, using fallback {3}x{4}", 
                                p.sourceInfo.adapterId.HighPart, p.sourceInfo.adapterId.LowPart, p.sourceInfo.id, width, height);
                            Log.Info("⚠️ This may indicate the display API returned incomplete data");
                        }

                        var pathKey = $"{p.sourceInfo.adapterId.HighPart:X}:{p.sourceInfo.adapterId.LowPart:X}:" +
                                      $"{p.sourceInfo.id}:{p.targetInfo.id}:{width}x{height}";
                        Log.Debug("🔑 Path key: {0}", pathKey);
                        return pathKey;
                    }
                    catch (Exception ex)
                    {
                        Log.Info("🚨 Error processing display path: {0}, using fallback", ex.Message);
                        return $"0:0:0:0:1920x1080"; // Safe fallback
                    }
                });

                var stableKey = string.Join("|", parts.OrderBy(s => s));   // order-independent
                Log.Info("🔑 Final stable display key: {0}", stableKey);
                return stableKey;
            }
            catch (Exception ex)
            {
                Log.Info("❌ Error building stable display key: {0}, falling back to coordinate-based key", ex.Message);
                return null; // Fall back to coordinate-based key
            }
        }

        /// <summary>
        /// Safely get resolution from DisplayConfig data, handling invalid mode indices
        /// </summary>
        private static (uint width, uint height) GetResolution(User32.DISPLAYCONFIG_PATH_INFO path,
                                                              User32.DISPLAYCONFIG_MODE_INFO[] modes)
        {
            try
            {
                Log.Debug("🔍 DEBUG: GetResolution called for adapter {0}:{1:X} source {2}, mode index {3}",
                    path.sourceInfo.adapterId.HighPart, path.sourceInfo.adapterId.LowPart, 
                    path.sourceInfo.id, path.sourceInfo.modeInfoIdx);
                Log.Debug("🔍 DEBUG: Total modes available: {0}", modes.Length);
                
                // Log all modes for debugging
                for (int i = 0; i < modes.Length; i++)
                {
                    var mode = modes[i];
                    Log.Debug("🔍 DEBUG: Mode {0}: Type={1}, Adapter={2}:{3:X}, ID={4}", 
                        i, mode.infoType, mode.adapterId.HighPart, mode.adapterId.LowPart, mode.id);
                    
                    try
                    {
                        if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                        {
                            Log.Debug("🔍 DEBUG: Source Mode {0}: Size={1}x{2}, Format={3}",
                                i, mode.modeInfo.sourceMode.width, mode.modeInfo.sourceMode.height,
                                mode.modeInfo.sourceMode.pixelFormat);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("🔍 DEBUG: Mode {0}: Error accessing source mode data: {1}", i, ex.Message);
                    }
                }
                
                // Check if we have a valid mode index
                if (path.sourceInfo.modeInfoIdx != User32.USER32_MODE_IDX_INVALID &&
                    path.sourceInfo.modeInfoIdx < modes.Length)
                {
                    var mode = modes[path.sourceInfo.modeInfoIdx].modeInfo.sourceMode;
                    
                    // Validate resolution values are reasonable (prevent corrupted data)
                    if (mode.width > 0 && mode.height > 0 && 
                        mode.width <= 32768 && mode.height <= 32768)
                    {
                        return (mode.width, mode.height);
                    }
                    else
                    {
                        Log.Debug("🚨 Invalid resolution from mode index {0}: {1}x{2}, using fallback", 
                            path.sourceInfo.modeInfoIdx, mode.width, mode.height);
                    }
                }

                // Fallback: find first source mode that matches this adapter/source id
                foreach (var mode in modes)
                {
                    if (mode.infoType == User32.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE &&
                        mode.adapterId.HighPart == path.sourceInfo.adapterId.HighPart &&
                        mode.adapterId.LowPart == path.sourceInfo.adapterId.LowPart &&
                        mode.id == path.sourceInfo.id)
                    {
                        // Validate resolution values before using them
                        if (mode.modeInfo.sourceMode.width > 0 && mode.modeInfo.sourceMode.height > 0 && 
                            mode.modeInfo.sourceMode.width <= 32768 && mode.modeInfo.sourceMode.height <= 32768)
                        {
                            return (mode.modeInfo.sourceMode.width, mode.modeInfo.sourceMode.height);
                        }
                        else
                        {
                            Log.Debug("🚨 Invalid resolution from fallback search: {0}x{1}, using default", 
                                mode.modeInfo.sourceMode.width, mode.modeInfo.sourceMode.height);
                        }
                    }
                }

                // Final fallback
                Log.Info("🚨 No valid resolution found, using default 1920x1080");
                return (1920u, 1080u);
            }
            catch (Exception ex)
            {
                Log.Info("🚨 Exception in GetResolution: {0}, using default 1920x1080", ex.Message);
                return (1920u, 1080u);
            }
        }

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
                    Log.Debug("📊 Creating DesktopDisplayMetrics with stable key");
                    var metrics = new DesktopDisplayMetrics();
                    metrics.key = stableKey;
                    
                    // Build monitor resolutions using existing logic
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
