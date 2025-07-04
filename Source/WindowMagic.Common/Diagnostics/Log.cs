using System;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace WindowMagic.Common.Diagnostics
{
    public class Log
    {
        // Dynamic log level control
        public enum LogLevel
        {
            Error = 0,
            Info = 1,
            Trace = 2,
            Debug = 3
        }

        private static LogLevel _currentLogLevel = LogLevel.Debug; // Default to Info level
        public static LogLevel CurrentLogLevel 
        { 
            get => _currentLogLevel;
            set => _currentLogLevel = value;
        }

        public static bool IsDebugEnabled => _currentLogLevel >= LogLevel.Debug;
        public static bool IsTraceEnabled => _currentLogLevel >= LogLevel.Trace;

        static Log()
        {
            var config = new LoggingConfiguration();

            // Step 2. Create targets and add them to the configuration 
            var consoleTarget = new ColoredConsoleTarget();
            config.AddTarget("console", consoleTarget);

            var fileTarget = new FileTarget();
            config.AddTarget("file", fileTarget);

            // Step 3. Set target properties 
            consoleTarget.Layout = @"${date:format=HH\\:mm\\:ss} ${logger} ${message}";
            fileTarget.FileName = "${basedir}/PersistentWindows.Log";
            fileTarget.Layout = "${date:format=HH\\:mm\\:ss} ${logger} ${message}";

            // Step 4. Define rules
            var rule1 = new LoggingRule("*", NLog.LogLevel.Trace, consoleTarget);
            config.LoggingRules.Add(rule1);

            var rule2 = new LoggingRule("*", NLog.LogLevel.Trace, fileTarget);
            config.LoggingRules.Add(rule2);

            // Step 5. Activate the configuration
            LogManager.Configuration = config;
        }

        /// <summary>
        /// Occurs when something is logged. STATIC EVENT!
        /// </summary>
        public static event Action<LogLevel, string> LogEvent;

        private static Logger _logger; 
        private static Logger Logger
        {
            get
            {
                if(_logger == null)
                {
                    _logger = LogManager.GetLogger("Logger");
                }
                return _logger;
            }
        }

        private static void RaiseLogEvent(LogLevel level, string message)
        {
            // could, should, would write a new logging target but this is brute force faster
            LogEvent?.Invoke(level, message);
        }

        public static void Debug(string format, params object[] args)
        {
            if (_currentLogLevel >= LogLevel.Debug)
            {
                var message = Format(format, args);
                Logger.Debug(message);
                RaiseLogEvent(LogLevel.Debug, message);
            }
        }

        public static void Trace(string format, params object[] args)
        {
            if (_currentLogLevel >= LogLevel.Trace)
            {
                var message = Format(format, args);
                Logger.Trace(message);
                RaiseLogEvent(LogLevel.Trace, message);
            }
        }

        public static void Info(string format, params object[] args)
        {
            if (_currentLogLevel >= LogLevel.Info)
            {
                var message = Format(format, args);
                Logger.Info(message);
                RaiseLogEvent(LogLevel.Info, message);
            }
        }

        public static void Error(string format, params object[] args)
        {
            if (_currentLogLevel >= LogLevel.Error)
            {
                var message = Format(format, args);
                Logger.Error(message);
                RaiseLogEvent(LogLevel.Error, message);
            }
        }

        /// <summary>
        /// Since string.Format doesn't like args being null or having no entries.
        /// </summary>
        /// <param name="format">The format.</param>
        /// <param name="args">The args.</param>
        /// <returns></returns>
        private static string Format(string format, params object[] args)
        {
            var message = args == null || args.Length == 0 ? format : string.Format(format, args);
            return $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        }
    }
}
