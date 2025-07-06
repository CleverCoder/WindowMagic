using System.Collections.ObjectModel;
using System.Windows.Input;
using WindowMagic.Common.Diagnostics;

namespace WindowMagic.WpfShell
{
    public class DiagnosticsViewModel : BindableBase, IDisposable
    {
        private readonly object logLock = new();
        private const int MaxLogEntries = 1000; // Limit log entries to prevent memory issues

        public DiagnosticsViewModel()
        {
            LogEntries = new ObservableCollection<string>();
            SetLogLevelCommand = new DelegateCommand<string>(SetLogLevel);
            ClearLogCommand = new DelegateCommand(ClearLog);

            // Subscribe to log events
            Log.LogEvent += OnLogEvent;

            // Initialize log level properties
            UpdateLogLevelProperties();

            AutoScroll = true;
            StatusText = $"Logging at {Log.CurrentLogLevel} level";
        }

        private ObservableCollection<string> logEntries;
        public ObservableCollection<string> LogEntries
        {
            get => logEntries;
            set => SetProperty(ref logEntries, value);
        }

        private bool autoScroll;
        public bool AutoScroll
        {
            get => autoScroll;
            set => SetProperty(ref autoScroll, value);
        }

        private string statusText;
        public string StatusText
        {
            get => statusText;
            set => SetProperty(ref statusText, value);
        }

        public int LogCount => LogEntries?.Count ?? 0;

        // Log level properties for radio button binding
        public bool IsErrorLevel => Log.CurrentLogLevel == Log.LogLevel.Error;
        public bool IsInfoLevel => Log.CurrentLogLevel == Log.LogLevel.Info;
        public bool IsTraceLevel => Log.CurrentLogLevel == Log.LogLevel.Trace;
        public bool IsDebugLevel => Log.CurrentLogLevel == Log.LogLevel.Debug;

        // Commands
        public ICommand SetLogLevelCommand { get; }
        public ICommand ClearLogCommand { get; }

        private void OnLogEvent(Log.LogLevel level, string message)
        {
            // Use dispatcher to update UI from any thread
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                lock (logLock)
                {
                    // Add timestamp and level prefix
                    string logEntry = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
                    LogEntries.Add(logEntry);

                    // Limit the number of log entries to prevent memory issues
                    if (LogEntries.Count > MaxLogEntries)
                    {
                        LogEntries.RemoveAt(0);
                    }

                    OnPropertyChanged(new (nameof(LogCount)));
                }
            }));
        }

        private void SetLogLevel(string levelString)
        {
            if (Enum.TryParse<Log.LogLevel>(levelString, out var level))
            {
                Log.CurrentLogLevel = level;
                UpdateLogLevelProperties();
                StatusText = $"Log level changed to {level}";

                // Add a log entry about the level change
                Log.Info("Diagnostics window: Log level changed to {0}", level);
            }
        }

        private void UpdateLogLevelProperties()
        {
            OnPropertyChanged(new(nameof(IsErrorLevel)));
            OnPropertyChanged(new (nameof(IsInfoLevel)));
            OnPropertyChanged(new (nameof(IsTraceLevel)));
            OnPropertyChanged(new (nameof(IsDebugLevel)));
        }

        private void ClearLog()
        {
            lock (logLock)
            {
                LogEntries.Clear();
                OnPropertyChanged(new (nameof(LogCount)));
                StatusText = "Log cleared";
            }
        }

        public void Dispose()
        {
            // Unsubscribe from log events to prevent memory leaks
            Log.LogEvent -= OnLogEvent;
        }
    }
}
