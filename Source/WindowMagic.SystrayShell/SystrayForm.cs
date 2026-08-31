using System;
using System.Linq;
using System.Windows.Forms;
using WindowMagic.Common;
using WindowMagic.Common.Configuration;
using WindowMagic.Common.Diagnostics;
using WindowMagic.WpfShell;
using System.Security.Principal;
using System.Diagnostics;

namespace WindowMagic.SystrayShell
{
    public partial class SystrayForm : Form
    {
        private readonly PersistentWindowProcessor pwp;
        public MainWindow MainView { get; set; }
    private bool elevationChecked = false;
    private bool notifiedElevation = false;

        public SystrayForm(PersistentWindowProcessor pwp)
        {
            this.pwp = pwp;
            InitializeComponent();

            // Add left-click handler to show context menu
            this.notifyIconMain.MouseClick += NotifyIconMain_MouseClick;

            // Subscribe to restoration lifecycle events
            this.pwp.RestorationStarted += OnRestorationStarted;
            this.pwp.RestorationCompleted += OnRestorationCompleted;
            this.pwp.RestorationCancelled += OnRestorationCancelled;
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

            // Update the startup menu item state
            UpdateStartupMenuItemState();

            // Elevation advisory
            CheckElevationAndNotify();
        }

        private void CheckElevationAndNotify()
        {
            if (elevationChecked) return;
            elevationChecked = true;
            bool isAdmin = false;
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { }

            if (!isAdmin)
            {
                restartElevatedToolStripMenuItem.Visible = true;
                if (!notifiedElevation)
                {
                    notifiedElevation = true;
                    try
                    {
                        notifyIconMain.BalloonTipTitle = "WindowMagic";
                        notifyIconMain.BalloonTipText = "Running non-elevated. Some windows (e.g., Terminal/Admin apps) may not restore. Use 'Restart Elevated'.";
                        notifyIconMain.ShowBalloonTip(5000);
                    }
                    catch { }
                }
            }
        }

        private void OnRestorationStarted()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)OnRestorationStarted); return; }
                cancelRestoreToolStripMenuItem.Visible = true;
                notifyIconMain.Text = "Restoring layout... (click icon to cancel)";
                notifyIconMain.BalloonTipTitle = "WindowMagic";
                notifyIconMain.BalloonTipText = "Restoring window layout... click to cancel.";
                notifyIconMain.ShowBalloonTip(3000);
            }
            catch { }
        }

        private void OnRestorationCompleted()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)OnRestorationCompleted); return; }
                cancelRestoreToolStripMenuItem.Visible = false;
                notifyIconMain.Text = $"Window Magic {Application.ProductVersion}";
                notifyIconMain.BalloonTipTitle = "WindowMagic";
                notifyIconMain.BalloonTipText = "Layout restore completed.";
                notifyIconMain.ShowBalloonTip(1500);
            }
            catch { }
        }

        private void OnRestorationCancelled()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)OnRestorationCancelled); return; }
                cancelRestoreToolStripMenuItem.Visible = false;
                notifyIconMain.Text = $"Window Magic {Application.ProductVersion}";
                notifyIconMain.BalloonTipTitle = "WindowMagic";
                notifyIconMain.BalloonTipText = "Layout restore cancelled.";
                notifyIconMain.ShowBalloonTip(1500);
            }
            catch { }
        }

        private void CancelRestoreToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            pwp.CancelRestoration();
        }

        private void RestartElevatedToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            try
            {
                var exe = Application.ExecutablePath;
                var psi = new ProcessStartInfo(exe)
                {
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psi);
                Application.Exit();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to restart elevated: {ex.Message}", "WindowMagic", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void LaunchAtStartupToolStripMenuItemClickHandler(object sender, EventArgs e)
        {
            var menuItem = sender as ToolStripMenuItem;
            if (menuItem != null)
            {
                bool newState = menuItem.Checked;
                bool success = ApplicationConfig.Instance.SetLaunchAtStartup(newState);
                
                if (!success)
                {
                    // Revert the checkbox state if the operation failed
                    menuItem.Checked = !newState;
                    MessageBox.Show("Failed to update startup settings. Please check your permissions.", 
                                    "WindowMagic", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    Log.Info($"Launch at startup {(newState ? "enabled" : "disabled")}");
                }
            }
        }

        private void UpdateStartupMenuItemState()
        {
            try
            {
                ApplicationConfig.Instance.Refresh();
                var launchAtStartupMenuItem = this.contextMenuStripSysTray.Items
                    .OfType<ToolStripMenuItem>()
                    .FirstOrDefault(item => item.Name == "launchAtStartupToolStripMenuItem");
                
                if (launchAtStartupMenuItem != null)
                {
                    launchAtStartupMenuItem.Checked = ApplicationConfig.Instance.IsLaunchAtStartupEnabled;
                }
            }
            catch (Exception ex)
            {
                Log.Info($"Failed to update startup menu item state: {ex.Message}");
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
        }
    }
}
