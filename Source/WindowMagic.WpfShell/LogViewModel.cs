using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Configuration;
using Prism.Mvvm;

namespace WindowMagic.WpfShell
{
    public class LogViewModel : BindableBase, IDisposable
    {
        private readonly object logLock = new();
    private const int MaxLogEntries = 2000; // Increased per requirement

        public LogViewModel()
        {
            LogEntries = new ObservableCollection<string>();
            BindingOperations.EnableCollectionSynchronization(LogEntries, logLock);

            AutoScroll = true;
            StatusText = $"Logging {(Log.LoggingEnabled ? "enabled" : "disabled")}";

            // Subscribe to log events
            Log.LogEvent += OnLogEvent;

            // Add initialization log entry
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

        private void OnLogEvent(string message)
        {
            // Log messages already contain timestamps from the logging system
            lock (logLock)
            {
                LogEntries.Add(message);
                if (LogEntries.Count > MaxLogEntries)
                {
                    LogEntries.RemoveAt(0);
                }
            }
            OnPropertyChanged(new(nameof(LogCount)));
        }

        internal void ClearLog()
        {
            lock (logLock)
            {
                LogEntries.Clear();
                OnPropertyChanged(new(nameof(LogCount)));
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
                    allLogs = string.Join(Environment.NewLine, LogEntries);
                }

                if (!string.IsNullOrEmpty(allLogs))
                {
                    System.Windows.Clipboard.SetText(allLogs);
                    StatusText = $"Copied {LogEntries.Count} log entries to clipboard";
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

        public void Dispose()
        {
            // Unsubscribe from log events to prevent memory leaks
            Log.LogEvent -= OnLogEvent;
        }
    }
}
