using System;
using System.IO;
using Microsoft.Extensions.Configuration;

namespace WindowMagic.Common.Configuration
{
    public enum WindowMagicLogLevel
    {
        Off = -1,
        Info = 0,
        Debug = 1
    }

    public class WindowMagicLoggingSettings
    {
        public string LogLevel { get; set; } = "Info";
        public int MaxInMemoryLogEntries { get; set; } = 1000;
        public bool EnableFileLogging { get; set; } = false;
        public bool EnableDebugConsoleLogging { get; set; } = false;
        
        // Helper property to check if any logging is enabled
        public bool IsLoggingEnabled => GetLogLevel() != WindowMagicLogLevel.Off;
        
        public WindowMagicLogLevel GetLogLevel()
        {
            return LogLevel?.ToLower() switch
            {
                "off" => WindowMagicLogLevel.Off,
                "info" => WindowMagicLogLevel.Info,
                "debug" => WindowMagicLogLevel.Debug,
                _ => WindowMagicLogLevel.Info
            };
        }
        
        public void SetLogLevel(WindowMagicLogLevel level)
        {
            LogLevel = level switch
            {
                WindowMagicLogLevel.Off => "Off",
                WindowMagicLogLevel.Info => "Info",
                WindowMagicLogLevel.Debug => "Debug",
                _ => "Info"
            };
        }
    }

    public class LoggingConfig
    {
        private static LoggingConfig _instance;
        private static readonly object _lock = new object();
        private static IConfiguration _configuration;
        private WindowMagicLoggingSettings _settings;
        private static bool _isInitialized = false;

        // Check if the configuration system has been initialized
        public static bool IsInitialized => _isInitialized;

        // Legacy singleton pattern for backward compatibility
        public static LoggingConfig Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new LoggingConfig();
                        }
                    }
                }
                return _instance;
            }
        }

        public static void Initialize(IConfiguration configuration)
        {
            _configuration = configuration;
            _instance = new LoggingConfig();
            _isInitialized = true;
        }

        public static void InitializeWithDefaults()
        {
            _configuration = null;
            _instance = new LoggingConfig();
            _isInitialized = true;
        }

        private LoggingConfig()
        {
            LoadConfiguration();
        }

        private void LoadConfiguration()
        {
            try
            {
                if (_configuration != null)
                {
                    _settings = new WindowMagicLoggingSettings();
                    _configuration.GetSection("WindowMagic:Logging").Bind(_settings);
                }
                else
                {
                    // Fallback for legacy usage
                    _settings = new WindowMagicLoggingSettings();
                    ApplyDebugDefaults();
                }
            }
            catch (Exception)
            {
                _settings = new WindowMagicLoggingSettings();
                ApplyDebugDefaults();
            }
        }

        private void ApplyDebugDefaults()
        {
#if DEBUG
            _settings.EnableDebugConsoleLogging = true;
#endif
        }

        // Legacy properties for backward compatibility
        public WindowMagicLogLevel LogLevel
        {
            get => _settings.GetLogLevel();
            set => _settings.SetLogLevel(value);
        }

        public int MaxInMemoryLogEntries
        {
            get => _settings.MaxInMemoryLogEntries;
            set => _settings.MaxInMemoryLogEntries = value;
        }

        public bool EnableFileLogging
        {
            get => _settings.EnableFileLogging;
            set => _settings.EnableFileLogging = value;
        }

        public bool EnableDebugConsoleLogging
        {
            get => _settings.EnableDebugConsoleLogging;
            set => _settings.EnableDebugConsoleLogging = value;
        }

        public bool IsLoggingEnabled => _settings.IsLoggingEnabled;

        /// <summary>
        /// Apply command line arguments to override config settings
        /// </summary>
        public void ApplyCommandLineArgs(string[] args)
        {
            foreach (var arg in args)
            {
                switch (arg.ToLower())
                {
                    case "--log-to-file":
                    case "-f":
                        EnableFileLogging = true;
                        break;
                    case "--debug-console":
                    case "-d":
                        EnableDebugConsoleLogging = true;
                        break;
                }
            }
        }

        public void SaveConfiguration()
        {
            // For .NET 8.0 with IConfiguration, saving back to appsettings.json 
            // requires more complex logic. For now, we'll keep settings in memory.
            // In a production app, you'd typically use user settings or a separate config file.
        }
    }
}
