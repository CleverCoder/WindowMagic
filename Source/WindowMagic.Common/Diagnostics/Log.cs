using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using WindowMagic.Common.Configuration;

namespace WindowMagic.Common.Diagnostics
{
    public class Log
    {
        private static readonly object _lockObject = new object();
        private static readonly List<string> _memoryLogs = new List<string>();

        /// <summary>
        /// Occurs when something is logged. Used by the log viewer UI.
        /// </summary>
        public static event Action<string> LogEvent;

        /// <summary>
        /// Gets the current log level from configuration
        /// </summary>
        public static WindowMagicLogLevel CurrentLogLevel => LoggingConfig.Instance.LogLevel;

        /// <summary>
        /// Gets whether logging is enabled (not OFF)
        /// </summary>
        public static bool LoggingEnabled => LoggingConfig.Instance.IsLoggingEnabled;

        /// <summary>
        /// Determines if a log level should be written based on current configuration
        /// </summary>
        private static bool ShouldLog(WindowMagicLogLevel level)
        {
            return LoggingConfig.Instance.IsLoggingEnabled && level <= CurrentLogLevel;
        }

        /// <summary>
        /// Write an INFO level log message
        /// </summary>
        public static void Info(string format, params object[] args)
        {
            WriteWithLevel(WindowMagicLogLevel.Info, format, args);
        }

        /// <summary>
        /// Write a DEBUG level log message
        /// </summary>
        public static void Debug(string format, params object[] args)
        {
            WriteWithLevel(WindowMagicLogLevel.Debug, format, args);
        }

        /// <summary>
        /// Write a log message at the specified level
        /// </summary>
        private static void WriteWithLevel(WindowMagicLogLevel level, string format, params object[] args)
        {
            if (!ShouldLog(level))
                return;

            try
            {
                var message = Format(format, args);
                var levelPrefix = level == WindowMagicLogLevel.Debug ? "[DEBUG] " : "";
                var timestampedMessage = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {levelPrefix}{message}";
                
                lock (_lockObject)
                {
                    var config = LoggingConfig.Instance;
                    
                    // Always store in memory when logging is enabled (for UI display)
                    if (config.IsLoggingEnabled)
                    {
                        _memoryLogs.Add(timestampedMessage);
                        
                        // Keep memory logs within limits
                        if (_memoryLogs.Count > config.MaxInMemoryLogEntries)
                        {
                            _memoryLogs.RemoveAt(0);
                        }
                    }

                    // Always raise the event for the UI when logging is enabled
                    if (config.IsLoggingEnabled)
                    {
                        LogEvent?.Invoke(timestampedMessage);
                    }

                    // Write to debug console if enabled (VSCode Debug Console)
                    if (config.EnableDebugConsoleLogging)
                    {
                        System.Diagnostics.Debug.WriteLine(timestampedMessage);
                    }

                    // Write to file if enabled
                    if (config.EnableFileLogging)
                    {
                        WriteToFile(timestampedMessage);
                    }
                }
            }
            catch
            {
                // Ignore logging errors - don't want to crash the app due to logging issues
            }
        }

        /// <summary>
        /// Gets all log messages stored in memory since startup
        /// </summary>
        public static IReadOnlyList<string> GetMemoryLogs()
        {
            lock (_lockObject)
            {
                return _memoryLogs.AsReadOnly();
            }
        }

        /// <summary>
        /// Clear all log messages from memory
        /// </summary>
        public static void ClearMemoryLogs()
        {
            lock (_lockObject)
            {
                _memoryLogs.Clear();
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

        /// <summary>
        /// Gets whether file logging is currently enabled
        /// </summary>
        public static bool FileLoggingEnabled => LoggingConfig.Instance.EnableFileLogging;

        /// <summary>
        /// Write a log message (defaults to INFO level for backwards compatibility)
        /// </summary>
        public static void Write(string format, params object[] args)
        {
            WriteWithLevel(WindowMagicLogLevel.Info, format, args);
        }

        private static void WriteToFile(string message)
        {
            try
            {
                var logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                if (!Directory.Exists(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }

                var logFile = Path.Combine(logDir, $"WindowMagic-{DateTime.Now:yyyy-MM-dd}.log");
                // Message is already timestamped, just add newline
                File.AppendAllText(logFile, $"{message}{Environment.NewLine}");
            }
            catch
            {
                // Ignore file write errors
            }
        }

        private static string Format(string format, params object[] args)
        {
            return args == null || args.Length == 0 ? format : string.Format(format, args);
        }

        /// <summary>
        /// Gets the current number of log entries in memory
        /// </summary>
        public static int GetMemoryLogCount()
        {
            lock (_lockObject)
            {
                return _memoryLogs.Count;
            }
        }
    }
}
