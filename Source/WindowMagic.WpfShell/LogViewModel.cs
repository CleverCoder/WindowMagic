using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Data;
using System.Windows;
using System.Linq;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Configuration;
using Prism.Mvvm;
using Prism.Commands;

namespace WindowMagic.WpfShell
{
    public class LogViewModel : BindableBase, IDisposable
    {
        private readonly object logLock = new();
        private const int MaxLogEntries = 1000; // Limit log entries to prevent memory issues

        public LogViewModel()
        {
            allLogEntries = new ObservableCollection<string>();
            filteredLogEntries = new ObservableCollection<string>();
            LogEntries = filteredLogEntries;
            BindingOperations.EnableCollectionSynchronization(allLogEntries, logLock);
            BindingOperations.EnableCollectionSynchronization(filteredLogEntries, logLock);

            ClearLogCommand = new DelegateCommand(ClearLog);
            CopyLogsCommand = new DelegateCommand(CopyLogsToClipboard);
            ClearSearchCommand = new DelegateCommand(ClearSearch);

            AutoScroll = true;
            StatusText = $"Logging {(Log.LoggingEnabled ? "enabled" : "disabled")}";

            // Subscribe to log events
            Log.LogEvent += OnLogEvent;

            // Add a simple test log entry
            Log.Write("Log window initialized");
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

        // Logging enabled property bound to checkbox (now simplified)
        public bool LoggingEnabled
        {
            get => LoggingConfig.Instance.IsLoggingEnabled;
            set
            {
                var newLevel = value ? WindowMagicLogLevel.Info : WindowMagicLogLevel.Off;
                if (LoggingConfig.Instance.LogLevel != newLevel)
                {
                    LoggingConfig.Instance.LogLevel = newLevel;
                    LoggingConfig.Instance.SaveConfiguration();
                    OnPropertyChanged(new(nameof(LoggingEnabled)));
                    StatusText = $"Logging {(value ? "enabled" : "disabled")}";
                    Log.Info("Logging {0}", value ? "enabled" : "disabled");
                }
            }
        }

        // Commands
        public ICommand ClearLogCommand { get; }
        public ICommand CopyLogsCommand { get; }
        public ICommand ClearSearchCommand { get; }

        // Search functionality
        private string searchText = string.Empty;
        public string SearchText
        {
            get => searchText;
            set
            {
                if (SetProperty(ref searchText, value))
                {
                    FilterLogEntries();
                }
            }
        }

        private ObservableCollection<string> allLogEntries;
        private ObservableCollection<string> filteredLogEntries;

        // Test method to manually trigger a log message
        public void TestLogMessage()
        {
            System.Diagnostics.Debug.WriteLine("DEBUG: TestLogMessage() called");

            // Test 1: Direct UI add
            lock (logLock)
            {
                LogEntries.Add($"[{DateTime.Now:HH:mm:ss.fff}] DIRECT: Test message added directly to UI");
                OnPropertyChanged(new(nameof(LogCount)));
            }

            // Test 2: Direct event test - bypass Log.Write completely
            OnLogEvent("DIRECT EVENT TEST: Calling OnLogEvent directly");

            // Test 3: Through Log system
            Log.Write("TEST: Manual log message triggered from UI at {0}", DateTime.Now);
            System.Diagnostics.Debug.WriteLine("DEBUG: TestLogMessage() Log.Write called");
        }

        private void OnLogEvent(string message)
        {
            var timestampedMessage = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";

            lock (logLock)
            {
                // Add to all entries
                allLogEntries.Add(timestampedMessage);
                if (allLogEntries.Count > MaxLogEntries)
                {
                    allLogEntries.RemoveAt(0);
                }

                // Add to filtered view if it matches search
                if (string.IsNullOrWhiteSpace(SearchText) ||
                    timestampedMessage.ToLowerInvariant().Contains(SearchText?.ToLowerInvariant() ?? ""))
                {
                    filteredLogEntries.Add(timestampedMessage);
                    if (filteredLogEntries.Count > MaxLogEntries)
                    {
                        filteredLogEntries.RemoveAt(0);
                    }
                }
            }
            OnPropertyChanged(new(nameof(LogCount)));
        }

        internal void ClearLog()
        {
            lock (logLock)
            {
                allLogEntries.Clear();
                filteredLogEntries.Clear();
                OnPropertyChanged(new (nameof(LogCount)));
                StatusText = "Log cleared";
            }
        }

        internal void CopyLogsToClipboard()
        {
            try
            {
                string allLogs;
                lock (logLock)
                {
                    // Copy filtered entries (what the user is currently viewing)
                    allLogs = string.Join(Environment.NewLine, filteredLogEntries);
                }

                if (!string.IsNullOrEmpty(allLogs))
                {
                    System.Windows.Clipboard.SetText(allLogs);
                    StatusText = $"Copied {filteredLogEntries.Count} log entries to clipboard";
                }
                else
                {
                    StatusText = "No log entries to copy";
                }
            }
            catch (Exception ex)
            {
                StatusText = $"Failed to copy logs: {ex.Message}";
            }
        }

        private void ClearSearch()
        {
            SearchText = string.Empty;
        }

        private void FilterLogEntries()
        {
            lock (logLock)
            {
                filteredLogEntries.Clear();

                if (string.IsNullOrWhiteSpace(SearchText))
                {
                    // No search - show all entries
                    foreach (var entry in allLogEntries)
                    {
                        filteredLogEntries.Add(entry);
                    }
                }
                else
                {
                    // Filter entries containing search text (case-insensitive)
                    var searchLower = SearchText.ToLowerInvariant();
                    foreach (var entry in allLogEntries)
                    {
                        if (entry.ToLowerInvariant().Contains(searchLower))
                        {
                            filteredLogEntries.Add(entry);
                        }
                    }
                }

                OnPropertyChanged(new(nameof(LogCount)));
            }
        }

        public void Dispose()
        {
            // Unsubscribe from log events to prevent memory leaks
            Log.LogEvent -= OnLogEvent;
        }
    }
}
