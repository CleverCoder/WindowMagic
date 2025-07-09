using System.Windows;
using WindowMagic.Common;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Configuration;

namespace WindowMagic.WpfShell
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public PersistentWindowProcessor Pwp { get; }
        public bool IsClosed { get; set; }

        // Expose logging state for binding
        public bool LoggingEnabled
        {
            get => LoggingConfig.Instance.EnableInMemoryLogging;
            set 
            { 
                LoggingConfig.Instance.EnableInMemoryLogging = value;
                LoggingConfig.Instance.SaveConfiguration();
            }
        }

        public MainWindow(PersistentWindowProcessor pwp)
        {
            this.Pwp = pwp;
            InitializeComponent();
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
    }
}
