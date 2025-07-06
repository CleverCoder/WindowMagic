using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Data;
using WindowMagic.Common.Diagnostics;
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
            LogEntries = new ObservableCollection<string>();
            BindingOperations.EnableCollectionSynchronization(LogEntries, logLock);

            ClearLogCommand = new DelegateCommand(ClearLog);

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

        // Logging enabled property bound to checkbox
        public bool LoggingEnabled
        {
            get => Log.LoggingEnabled;
            set
            {
                Log.LoggingEnabled = value;
                OnPropertyChanged(new(nameof(LoggingEnabled)));
                StatusText = $"Logging {(value ? "enabled" : "disabled")}";
                Log.Write("Logging {0}", value ? "enabled" : "disabled");
            }
        }

        // Commands
        public ICommand ClearLogCommand { get; }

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
            lock (logLock)
            {
                LogEntries.Add($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
                if (LogEntries.Count > MaxLogEntries)
                {
                    LogEntries.RemoveAt(0);
                }
            }
            OnPropertyChanged(new(nameof(LogCount)));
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
