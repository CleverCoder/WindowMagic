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
            this.captureLayoutToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.diagnosticsToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.logLevelToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.logLevelErrorToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.logLevelInfoToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.logLevelTraceToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.logLevelDebugToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.toolStripMenuItem1 = new System.Windows.Forms.ToolStripSeparator();
            this.toolStripMenuItem2 = new System.Windows.Forms.ToolStripSeparator();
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
            this.captureLayoutToolStripMenuItem,
            this.diagnosticsToolStripMenuItem,
            this.toolStripMenuItem1,
            this.logLevelToolStripMenuItem,
            this.toolStripMenuItem2,
            this.exitToolStripMenuItem});
            this.contextMenuStripSysTray.Name = "contextMenuStripSysTray";
            this.contextMenuStripSysTray.Size = new System.Drawing.Size(181, 120);
            //
            // captureLayoutToolStripMenuItem
            //
            this.captureLayoutToolStripMenuItem.Name = "captureLayoutToolStripMenuItem";
            this.captureLayoutToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.captureLayoutToolStripMenuItem.Text = "&Capture Current Layout";
            this.captureLayoutToolStripMenuItem.Click += new System.EventHandler(this.CaptureLayoutToolStripMenuItemClickHandler);
            //
            // diagnosticsToolStripMenuItem
            //
            this.diagnosticsToolStripMenuItem.Name = "diagnosticsToolStripMenuItem";
            this.diagnosticsToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.diagnosticsToolStripMenuItem.Text = "&Diagnostics";
            this.diagnosticsToolStripMenuItem.Click += new System.EventHandler(this.DiagnosticsToolStripMenuItemClickHandler);
            //
            // logLevelToolStripMenuItem
            //
            this.logLevelToolStripMenuItem.DropDownItems.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.logLevelErrorToolStripMenuItem,
            this.logLevelInfoToolStripMenuItem,
            this.logLevelTraceToolStripMenuItem,
            this.logLevelDebugToolStripMenuItem});
            this.logLevelToolStripMenuItem.Name = "logLevelToolStripMenuItem";
            this.logLevelToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.logLevelToolStripMenuItem.Text = "&Log Level";
            //
            // logLevelErrorToolStripMenuItem
            //
            this.logLevelErrorToolStripMenuItem.Name = "logLevelErrorToolStripMenuItem";
            this.logLevelErrorToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.logLevelErrorToolStripMenuItem.Text = "&Error Only";
            this.logLevelErrorToolStripMenuItem.Click += new System.EventHandler(this.LogLevelErrorToolStripMenuItemClickHandler);
            //
            // logLevelInfoToolStripMenuItem
            //
            this.logLevelInfoToolStripMenuItem.Checked = true;
            this.logLevelInfoToolStripMenuItem.Name = "logLevelInfoToolStripMenuItem";
            this.logLevelInfoToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.logLevelInfoToolStripMenuItem.Text = "&Info";
            this.logLevelInfoToolStripMenuItem.Click += new System.EventHandler(this.LogLevelInfoToolStripMenuItemClickHandler);
            //
            // logLevelTraceToolStripMenuItem
            //
            this.logLevelTraceToolStripMenuItem.Name = "logLevelTraceToolStripMenuItem";
            this.logLevelTraceToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.logLevelTraceToolStripMenuItem.Text = "&Trace";
            this.logLevelTraceToolStripMenuItem.Click += new System.EventHandler(this.LogLevelTraceToolStripMenuItemClickHandler);
            //
            // logLevelDebugToolStripMenuItem
            //
            this.logLevelDebugToolStripMenuItem.Name = "logLevelDebugToolStripMenuItem";
            this.logLevelDebugToolStripMenuItem.Size = new System.Drawing.Size(180, 22);
            this.logLevelDebugToolStripMenuItem.Text = "&Debug";
            this.logLevelDebugToolStripMenuItem.Click += new System.EventHandler(this.LogLevelDebugToolStripMenuItemClickHandler);
            //
            // toolStripMenuItem1
            //
            this.toolStripMenuItem1.Name = "toolStripMenuItem1";
            this.toolStripMenuItem1.Size = new System.Drawing.Size(177, 6);
            //
            // toolStripMenuItem2
            //
            this.toolStripMenuItem2.Name = "toolStripMenuItem2";
            this.toolStripMenuItem2.Size = new System.Drawing.Size(177, 6);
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
        private System.Windows.Forms.ToolStripMenuItem captureLayoutToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem diagnosticsToolStripMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripMenuItem1;
        private System.Windows.Forms.ToolStripMenuItem logLevelToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem logLevelErrorToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem logLevelInfoToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem logLevelTraceToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem logLevelDebugToolStripMenuItem;
        private System.Windows.Forms.ToolStripSeparator toolStripMenuItem2;
        private System.Windows.Forms.ToolStripMenuItem exitToolStripMenuItem;
    }
}

