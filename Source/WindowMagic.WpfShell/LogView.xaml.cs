using System;
using System.Collections.Specialized;
using System.Windows;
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

            // Create and set the ViewModel
            _viewModel = new LogViewModel();
            this.DataContext = _viewModel;

            // Subscribe to collection changes for auto-scrolling
            if (_viewModel?.LogEntries != null)
            {
                _viewModel.LogEntries.CollectionChanged += LogEntries_CollectionChanged;
            }
        }

        private void LogEntries_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // Auto-scroll to bottom when new log entries are added
            if (_viewModel?.AutoScroll == true && e.Action == NotifyCollectionChangedAction.Add)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (logListBox?.Items?.Count > 0)
                    {
                        var lastItem = logListBox.Items[logListBox.Items.Count - 1];
                        if (lastItem != null)
                        {
                            logListBox.ScrollIntoView(lastItem);
                        }
                    }
                }));
            }
        }

        // Clean up when the control is unloaded
        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            Dispose();
        }

        private void TestLogButton_Click(object sender, RoutedEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine("DEBUG: TestLogButton_Click called");
            System.Diagnostics.Debug.WriteLine($"DEBUG: _viewModel is null: {_viewModel == null}");
            
            if (_viewModel != null)
            {
                System.Diagnostics.Debug.WriteLine("DEBUG: About to call _viewModel.TestLogMessage()");
                _viewModel.TestLogMessage();
                System.Diagnostics.Debug.WriteLine("DEBUG: Called _viewModel.TestLogMessage()");
            }
            else
            {
                System.Diagnostics.Debug.WriteLine("DEBUG: _viewModel is NULL!");
            }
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
                // Unsubscribe from events to prevent memory leaks
                if (_viewModel?.LogEntries != null)
                {
                    _viewModel.LogEntries.CollectionChanged -= LogEntries_CollectionChanged;
                }

                // Dispose the ViewModel
                _viewModel?.Dispose();
                _viewModel = null;

                _disposed = true;
            }
        }
    }
}
