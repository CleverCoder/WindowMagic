using System;

namespace WindowMagic.Common.Configuration
{
    /// <summary>
    /// Centralized configuration management for WindowMagic
    /// </summary>
    public static class WindowMagicConfig
    {
        // Timing Configuration
        public static class Timing
        {
            public const int DefaultCheckIntervalMs = 800;
            public const int StandardStabilityTimeMs = 1500;
            public const int DisplayPortStabilityTimeMs = 2000;
            public const int MaxStabilizationWaitMs = 12000;
            public const int DelayedCaptureTimeMs = 3000;
            public const int DisplayChangeStabilizationMs = 15000;
            public const int PowerResumeDelayMs = 12000;
        }

        // Window Filtering Configuration
        public static class WindowFiltering
        {
            public static readonly string[] ExcludedTitles = {
                "Program Manager",
                "Task Manager", 
                "Windows Shell Experience Host",
                "Microsoft Text Input Application",
                "CodeSetup" // TODO: Investigate why this specific exclusion exists
            };

            public static readonly string[] ExcludedTitlePartials = {
                "Task Manager",
                "Windows Shell Experience Host", 
                "Microsoft Text Input Application"
            };
        }

        // Logging Configuration
        public static class Logging
        {
            public const int LogThrottleMs = 1000;
            public const int WindowMoveLogThrottleMs = 500;
            public const bool EnableVerbosePositionLogging = false; // Disable by default for performance
        }

        // Performance Configuration
        public static class Performance
        {
            public const int InitialDictionaryCapacity = 50; // Reasonable starting size
            public const double DisplayPortStabilityThreshold = 0.9; // 90% windows must be stable
        }

        // Display Detection Configuration
        public static class DisplayDetection
        {
            public const int MultiMonitorThreshold = 3; // 3+ monitors = DisplayPort timing
            public static readonly string[] DisplayPortIndicators = { "DP", "DISPLAYPORT" };
        }
    }
}
