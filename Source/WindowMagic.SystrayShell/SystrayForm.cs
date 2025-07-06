using System;
using System.Windows.Forms;
using WindowMagic.Common;
using WindowMagic.Common.Diagnostics;
using WindowMagic.WpfShell;

namespace WindowMagic.SystrayShell
{
    public partial class SystrayForm : Form
    {
        private readonly PersistentWindowProcessor pwp;
        public MainWindow MainView { get; set; }

        public SystrayForm(PersistentWindowProcessor pwp)
        {
            this.pwp = pwp;
            InitializeComponent();
            UpdateLogLevelMenuChecks();

            // Add left-click handler to show context menu
            this.notifyIconMain.MouseClick += NotifyIconMain_MouseClick;
        }

        private void NotifyIconMain_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                // Show the context menu at the current cursor position
                this.contextMenuStripSysTray.Show(Control.MousePosition);
            }
        }

        private void LogToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            bool shouldShow = false;
            if (this.MainView == null ||
                this.MainView.IsClosed)
            {
                this.MainView = new MainWindow(pwp);
                shouldShow = true;
            }

            if (shouldShow)
            {
                this.MainView.Show();
            }
        }

        private void CaptureLayoutToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            try
            {
                Log.Write("=== Manual Layout Capture Requested ===");

                // Force capture the current layout
                this.pwp.ForceCaptureLayout();

                // Show a notification
                this.notifyIconMain.ShowBalloonTip(3000, "Window Magic",
                    "Current window layout has been captured and saved.",
                    ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Log.Write("Error during manual layout capture: {0}", ex.ToString());
                this.notifyIconMain.ShowBalloonTip(5000, "Window Magic - Error",
                    "Failed to capture layout: " + ex.Message,
                    ToolTipIcon.Error);
            }
        }

        private void LogLevelErrorToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            Log.LoggingEnabled = !Log.LoggingEnabled;
            UpdateLogLevelMenuChecks();
            Log.Write("Logging {0}", Log.LoggingEnabled ? "enabled" : "disabled");
        }

        private void LogLevelInfoToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            Log.LoggingEnabled = !Log.LoggingEnabled;
            UpdateLogLevelMenuChecks();
            Log.Write("Logging {0}", Log.LoggingEnabled ? "enabled" : "disabled");
        }

        private void LogLevelTraceToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            Log.LoggingEnabled = !Log.LoggingEnabled;
            UpdateLogLevelMenuChecks();
            Log.Write("Logging {0}", Log.LoggingEnabled ? "enabled" : "disabled");
        }

        private void LogLevelDebugToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            Log.LoggingEnabled = !Log.LoggingEnabled;
            UpdateLogLevelMenuChecks();
            Log.Write("Logging {0}", Log.LoggingEnabled ? "enabled" : "disabled");
        }

        private void UpdateLogLevelMenuChecks()
        {
            // For now, just reflect the logging enabled state
            bool enabled = Log.LoggingEnabled;
            logLevelErrorToolStripMenuItem.Checked = enabled;
            logLevelInfoToolStripMenuItem.Checked = enabled;
            logLevelTraceToolStripMenuItem.Checked = enabled;
            logLevelDebugToolStripMenuItem.Checked = enabled;
        }

        private void ExitToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            this.notifyIconMain.Visible = false;
            this.notifyIconMain.Icon = null;
            Application.Exit();
        }

        private void SystrayForm_Load(object sender, EventArgs e)
        {
            // Hide the form and only show the system tray icon
            this.Hide();
            this.ShowInTaskbar = false;
            this.WindowState = FormWindowState.Minimized;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
        }
    }
}
