using System;
using System.IO;
using System.Text.Json;
using System.Diagnostics;

namespace WindowMagic.Common.Configuration
{
    public class LoggingConfig
    {
        public bool EnableInMemoryLogging { get; set; } = false;
        public bool EnableFileLogging { get; set; } = false;
        public bool EnableDebugConsoleLogging { get; set; } = false;
        public string LogLevel { get; set; } = "INFO";
        public bool ShowStartupLogs { get; set; } = true;
        public int MaxInMemoryLogEntries { get; set; } = 1000;

        private static LoggingConfig _instance;
        private static readonly object _lock = new object();
        private static string _configFilePath;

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
                            _instance = LoadConfiguration();
                        }
                    }
                }
                return _instance;
            }
        }

        private static LoggingConfig LoadConfiguration()
        {
            try
            {
                _configFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WindowMagic.config.json");
                
                if (File.Exists(_configFilePath))
                {
                    var jsonString = File.ReadAllText(_configFilePath);
                    var config = JsonSerializer.Deserialize<LoggingConfig>(jsonString);
                    
                    // Apply debug build defaults if not explicitly set
                    if (IsDebugBuild())
                    {
                        config.EnableInMemoryLogging = true;
                        config.EnableDebugConsoleLogging = true;
                    }
                    
                    return config;
                }
                else
                {
                    // Create default configuration
                    var defaultConfig = new LoggingConfig();
                    
                    if (IsDebugBuild())
                    {
                        defaultConfig.EnableInMemoryLogging = true;
                        defaultConfig.EnableDebugConsoleLogging = true;
                    }
                    
                    // Save default config for future use
                    defaultConfig.SaveConfiguration();
                    return defaultConfig;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error loading logging configuration: {ex.Message}");
                
                // Return safe defaults
                var fallbackConfig = new LoggingConfig();
                if (IsDebugBuild())
                {
                    fallbackConfig.EnableInMemoryLogging = true;
                    fallbackConfig.EnableDebugConsoleLogging = true;
                }
                return fallbackConfig;
            }
        }

        public void SaveConfiguration()
        {
            try
            {
                if (string.IsNullOrEmpty(_configFilePath))
                {
                    _configFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WindowMagic.config.json");
                }

                var options = new JsonSerializerOptions 
                { 
                    WriteIndented = true 
                };
                
                var jsonString = JsonSerializer.Serialize(this, options);
                File.WriteAllText(_configFilePath, jsonString);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving logging configuration: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply command line arguments to override config settings
        /// </summary>
        public void ApplyCommandLineArgs(string[] args)
        {
            foreach (var arg in args)
            {
                switch (arg.ToLower())
                {
                    case "--enable-logging":
                    case "-l":
                        EnableInMemoryLogging = true;
                        break;
                    case "--log-to-file":
                    case "-f":
                        EnableInMemoryLogging = true;
                        EnableFileLogging = true;
                        break;
                    case "--debug-console":
                    case "-d":
                        EnableDebugConsoleLogging = true;
                        break;
                    case "--verbose":
                    case "-v":
                        LogLevel = "DEBUG";
                        break;
                    case "--silent":
                    case "-s":
                        EnableInMemoryLogging = false;
                        EnableFileLogging = false;
                        EnableDebugConsoleLogging = false;
                        break;
                }
            }
        }

        private static bool IsDebugBuild()
        {
#if DEBUG
            return true;
#else
            return false;
#endif
        }
    }
}
