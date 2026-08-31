using System.Windows.Forms;

namespace WindowMagic.SystrayShell
{
    static class Globals
    {
        //use Application.ProductVersion instead
        //public const string Version = "";
    }

    partial class SystrayForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(SystrayForm));
            this.notifyIconMain = new System.Windows.Forms.NotifyIcon(this.components);
            this.contextMenuStripSysTray = new System.Windows.Forms.ContextMenuStrip(this.components);
            this.diagnosticsToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.launchAtStartupToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.cancelRestoreToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.restartElevatedToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.captureLayoutToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripMenuItem1 = new System.Windows.Forms.ToolStripSeparator();
            this.exitToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.contextMenuStripSysTray.SuspendLayout();
            this.SuspendLayout();
            //
            // notifyIconMain
            //
            this.notifyIconMain.ContextMenuStrip = this.contextMenuStripSysTray;
            this.notifyIconMain.Icon = ((System.Drawing.Icon)(resources.GetObject("notifyIconMain.Icon")));
            this.notifyIconMain.Text = $"Window Magic {Application.ProductVersion}";
            this.notifyIconMain.Visible = true;
            //
            // contextMenuStripSysTray
            //
            this.contextMenuStripSysTray.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.diagnosticsToolStripMenuItem,
            this.launchAtStartupToolStripMenuItem,
            this.captureLayoutToolStripMenuItem,
            this.cancelRestoreToolStripMenuItem,
            this.restartElevatedToolStripMenuItem,
            this.toolStripMenuItem1,
            this.exitToolStripMenuItem});
            this.contextMenuStripSysTray.Name = "contextMenuStripSysTray";
            this.contextMenuStripSysTray.Size = new System.Drawing.Size(181, 120);
            //
            // diagnosticsToolStripMenuItem
            //
            this.diagnosticsToolStripMenuItem.Name = "diagnosticsToolStripMenuItem";
            this.diagnosticsToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.diagnosticsToolStripMenuItem.Text = "&View Logs";
            this.diagnosticsToolStripMenuItem.Click += new System.EventHandler(this.LogToolStripMenuItemClickHandler);
            //
            // launchAtStartupToolStripMenuItem
            //
            this.launchAtStartupToolStripMenuItem.CheckOnClick = true;
            this.launchAtStartupToolStripMenuItem.Name = "launchAtStartupToolStripMenuItem";
            this.launchAtStartupToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.launchAtStartupToolStripMenuItem.Text = "&Launch at Startup";
            this.launchAtStartupToolStripMenuItem.Click += new System.EventHandler(this.LaunchAtStartupToolStripMenuItemClickHandler);
            //
            // cancelRestoreToolStripMenuItem
            //
            this.cancelRestoreToolStripMenuItem.Name = "cancelRestoreToolStripMenuItem";
            this.cancelRestoreToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.cancelRestoreToolStripMenuItem.Text = "Cancel Restoration";
            this.cancelRestoreToolStripMenuItem.Visible = false;
            this.cancelRestoreToolStripMenuItem.Click += new System.EventHandler(this.CancelRestoreToolStripMenuItemClickHandler);
            //
            // restartElevatedToolStripMenuItem
            //
            this.restartElevatedToolStripMenuItem.Name = "restartElevatedToolStripMenuItem";
            this.restartElevatedToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.restartElevatedToolStripMenuItem.Text = "Restart Elevated";
            this.restartElevatedToolStripMenuItem.Visible = false;
            this.restartElevatedToolStripMenuItem.Click += new System.EventHandler(this.RestartElevatedToolStripMenuItemClickHandler);
            //
            // toolStripMenuItem1
            //
            this.toolStripMenuItem1.Name = "toolStripMenuItem1";
            this.toolStripMenuItem1.Size = new System.Drawing.Size(177, 6);

            //
            // exitToolStripMenuItem
            //
            this.exitToolStripMenuItem.Name = "exitToolStripMenuItem";
            this.exitToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.exitToolStripMenuItem.Text = "E&xit";
            this.exitToolStripMenuItem.Click += new System.EventHandler(this.ExitToolStripMenuItemClickHandler);
            //
            // SystrayForm
            //
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(284, 261);
            this.Name = "SystrayForm";
            this.Text = "Window Magic";
            this.WindowState = System.Windows.Forms.FormWindowState.Minimized;
            this.ShowInTaskbar = false;
            this.Visible = false;
            this.Load += new System.EventHandler(this.SystrayForm_Load);
            this.contextMenuStripSysTray.ResumeLayout(false);
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.NotifyIcon notifyIconMain;
        private System.Windows.Forms.ContextMenuStrip contextMenuStripSysTray;
        private System.Windows.Forms.ToolStripMenuItem diagnosticsToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem launchAtStartupToolStripMenuItem;
    private System.Windows.Forms.ToolStripMenuItem cancelRestoreToolStripMenuItem;
    private System.Windows.Forms.ToolStripMenuItem restartElevatedToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem captureLayoutToolStripMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripMenuItem1;
        private System.Windows.Forms.ToolStripMenuItem exitToolStripMenuItem;
    }
}

