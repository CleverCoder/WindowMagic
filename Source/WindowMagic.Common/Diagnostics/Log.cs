using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace WindowMagic.Common.Diagnostics
{
    public class Log
    {
        private static bool _loggingEnabled = GetDefaultLoggingState();
        private static bool _fileLoggingEnabled = false;
        private static readonly object _lockObject = new object();

        /// <summary>
        /// Gets or sets whether logging is enabled
        /// </summary>
        public static bool LoggingEnabled 
        { 
            get => _loggingEnabled;
            set => _loggingEnabled = value;
        }

        /// <summary>
        /// Occurs when something is logged. Used by the log viewer UI.
        /// </summary>
        public static event Action<string> LogEvent;

        private static bool GetDefaultLoggingState()
        {
            // Check environment variable or command line flag
            return Environment.GetEnvironmentVariable("WINDOWMAGIC_ENABLE_LOGGING") == "true" ||
                   IsDebugBuild();
        }

        /// <summary>
        /// Enable file logging (only when explicitly requested via command line flag)
        /// </summary>
        public static void EnableFileLogging()
        {
            _fileLoggingEnabled = true;
        }

        private static bool IsDebugBuild()
        {
#if DEBUG
            return true;
#else
            return false;
#endif
        }

        public static void Write(string format, params object[] args)
        {
            try
            {
                var message = Format(format, args);
                
                lock (_lockObject)
                {
                    // Debug output to verify this method is being called
                    System.Diagnostics.Debug.WriteLine($"DEBUG: Log.Write called: {message}");
                    System.Diagnostics.Debug.WriteLine($"DEBUG: LogEvent has {LogEvent?.GetInvocationList()?.Length ?? 0} subscribers");
                    
                    // Always raise the event for the UI (in-memory logging) - regardless of enabled state
                    // This allows the UI to show all messages, and the UI can control what to display
                    LogEvent?.Invoke(message);
                    System.Diagnostics.Debug.WriteLine($"DEBUG: LogEvent?.Invoke called");

                    // Only do other logging if enabled
                    if (_loggingEnabled)
                    {
                        // Write to debug output in debug builds or when debugger is attached
                        if (IsDebugBuild() || Debugger.IsAttached)
                        {
                            System.Diagnostics.Debug.WriteLine(message);
                        }

                        // Write to console if requested
                        if (Environment.GetEnvironmentVariable("WINDOWMAGIC_LOG_TO_CONSOLE") == "true")
                        {
                            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
                        }

                        // Only write to file if explicitly enabled via command line flag
                        if (_fileLoggingEnabled)
                        {
                            WriteToFile(message);
                        }
                    }
                }
            }
            catch
            {
                // Ignore logging errors - don't want to crash the app due to logging issues
            }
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
                var logEntry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
                
                File.AppendAllText(logFile, logEntry);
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
    }
}
