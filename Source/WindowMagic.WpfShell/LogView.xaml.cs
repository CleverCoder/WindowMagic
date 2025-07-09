using System;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Specialized;
using UserControl = System.Windows.Controls.UserControl;

namespace WindowMagic.WpfShell
{
    /// <summary>
    /// Interaction logic for LogView.xaml
    /// </summary>
    public partial class LogView : UserControl, IDisposable
    {
        private LogViewModel _viewModel;
        private bool _disposed = false;

        public LogView()
        {
            InitializeComponent();
            _viewModel = new LogViewModel();
            DataContext = _viewModel;

            // Set up auto-scrolling when new log entries are added
            _viewModel.LogEntries.CollectionChanged += LogEntries_CollectionChanged;
        }

        private void LogEntries_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // Auto-scroll to bottom when new entries are added (if auto-scroll is enabled)
            if (_viewModel?.AutoScroll == true && e.Action == NotifyCollectionChangedAction.Add)
            {
                // Ensure we're on the UI thread
                if (Dispatcher.CheckAccess())
                {
                    ScrollToBottom();
                }
                else
                {
                    Dispatcher.BeginInvoke(() => ScrollToBottom());
                }
            }
        }

        private void ScrollToBottom()
        {
            if (LogEntriesListBox.Items.Count > 0)
            {
                LogEntriesListBox.ScrollIntoView(LogEntriesListBox.Items[LogEntriesListBox.Items.Count - 1]);
            }
        }

        private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
        {
            _viewModel?.ClearLog();
        }

        private void CopyToClipboardButton_Click(object sender, RoutedEventArgs e)
        {
            _viewModel?.CopyLogsToClipboard();
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                // Unsubscribe from collection changed events to prevent memory leaks
                if (_viewModel?.LogEntries != null)
                {
                    _viewModel.LogEntries.CollectionChanged -= LogEntries_CollectionChanged;
                }

                _viewModel?.Dispose();
                _disposed = true;
            }
        }
    }
}
