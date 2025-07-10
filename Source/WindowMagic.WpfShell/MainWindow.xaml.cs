using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Configuration;
using WindowMagic.Common;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Configuration;

namespace WindowMagic.WpfShell
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        public PersistentWindowProcessor Pwp { get; }
        public bool IsClosed { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;

        // Status text for the status bar
        public string StatusText => $"Log Level: {CurrentLogLevel} | Entries: {GetLogEntryCount()}";

        // Current log level for ComboBox binding
        public string CurrentLogLevel
        {
            get => LoggingConfig.Instance.LogLevel.ToString();
            set 
            { 
                if (System.Enum.TryParse<WindowMagicLogLevel>(value, out var level) && LoggingConfig.Instance.LogLevel != level)
                {
                    LoggingConfig.Instance.LogLevel = level;
                    LoggingConfig.Instance.SaveConfiguration();
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLogLevel)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
                    Log.Info("Log level changed to {0} from UI", level);
                }
            }
        }

        private int GetLogEntryCount()
        {
            // Simple implementation - could be improved with actual count from LogViewModel
            return LoggingConfig.Instance.IsLoggingEnabled ? Log.GetMemoryLogCount() : 0;
        }

        public MainWindow(PersistentWindowProcessor pwp)
        {
            this.Pwp = pwp;
            
            // Ensure LoggingConfig is initialized (in case WPF window is opened directly)
            EnsureConfigInitialized();
            
            InitializeComponent();
            
            // Ensure UI reflects current state
            this.Loaded += MainWindow_Loaded;
        }

        private void EnsureConfigInitialized()
        {
            // If LoggingConfig is not initialized, initialize it with default configuration
            if (!LoggingConfig.IsInitialized)
            {
                try
                {
                    var configuration = new ConfigurationBuilder()
                        .AddJsonFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json"), optional: true, reloadOnChange: true)
                        .Build();
                    
                    LoggingConfig.Initialize(configuration);
                }
                catch
                {
                    // Fallback to default configuration if something goes wrong
                    LoggingConfig.InitializeWithDefaults();
                }
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Force property change notifications to update UI
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLogLevel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        }

        protected override void OnClosed(System.EventArgs e)
        {
            base.OnClosed(e);
            IsClosed = true;
        }

        private void CaptureButton_Click(object sender, RoutedEventArgs e)
        {
            this.Pwp.ForceCaptureLayout();
            Log.Write("Layout captured manually");
        }

        private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
        {
            // Access LogView directly by name
            if (LogViewControl?.DataContext is LogViewModel viewModel)
            {
                viewModel.ClearLog();
            }
        }

        private void CopyLogsButton_Click(object sender, RoutedEventArgs e)
        {
            // Access LogView directly by name
            if (LogViewControl?.DataContext is LogViewModel viewModel)
            {
                viewModel.CopyLogsToClipboard();
            }
        }
    }
}
