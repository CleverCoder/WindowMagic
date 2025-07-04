using System;
using System.Collections.Specialized;
using System.Windows.Controls;
using System.Windows;
using WindowMagic.Common.Diagnostics;

namespace WindowMagic.WpfShell
{
    /// <summary>
    /// Interaction logic for DiagnosticsView.xaml
    /// </summary>
    public partial class DiagnosticsView : UserControl
    {
        private DiagnosticsViewModel _viewModel;

        public DiagnosticsView()
        {
            InitializeComponent();
            
            // Create and set the ViewModel
            _viewModel = new DiagnosticsViewModel();
            this.DataContext = _viewModel;
            
            // Subscribe to collection changes for auto-scrolling
            _viewModel.LogEntries.CollectionChanged += LogEntries_CollectionChanged;
        }

        private void LogEntries_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // Auto-scroll to bottom when new log entries are added
            if (_viewModel.AutoScroll && e.Action == NotifyCollectionChangedAction.Add)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (logListBox.Items.Count > 0)
                    {
                        logListBox.ScrollIntoView(logListBox.Items[logListBox.Items.Count - 1]);
                    }
                }));
            }
        }

        // Clean up when the control is unloaded
        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            _viewModel?.Dispose();
        }
    }
}
