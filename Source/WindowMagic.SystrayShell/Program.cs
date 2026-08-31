using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
using System.Security.Principal;
using System.ComponentModel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using WindowMagic.Common;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.Configuration;

namespace WindowMagic.SystrayShell
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            // Build configuration from appsettings.json
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                .Build();

            // Initialize modern logging configuration
            LoggingConfig.Initialize(configuration);

            // Initialize application configuration
            ApplicationConfig.Initialize(configuration);

            // Add global exception handlers to prevent crashes
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            try
            {
                // Windows Forms initialization must be called BEFORE creating any IWin32Window objects
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // Process command line arguments
                ProcessCommandLineArgs(args);

#if (!DEBUG)
            Mutex singleInstMutex = new Mutex(true, Application.ProductName);
            if (!singleInstMutex.WaitOne(TimeSpan.Zero, true))
            {
                MessageBox.Show($"Only one instance of {Application.ProductName} can be run!");
                return;
            }
            else
            {
                singleInstMutex.ReleaseMutex();
            }
#endif

            // Elevation: automatically attempt elevation for better window restoration
            try
            {
                if (!IsRunningAsAdmin())
                {
                    // Avoid infinite loop: detect marker arg
                    bool alreadyRequested = args.Any(a => a.Equals("--elevation-attempt", StringComparison.OrdinalIgnoreCase));
                    if (!alreadyRequested)
                    {
                        // Auto-elevate without prompting for now to test window restoration
                        Log.Info("Not running elevated, attempting automatic elevation...");
                        try
                        {
                            var exe = Process.GetCurrentProcess().MainModule?.FileName ?? Application.ExecutablePath;
                            var psi = new ProcessStartInfo(exe)
                            {
                                UseShellExecute = true,
                                Verb = "runas",
                                Arguments = string.Join(" ", args.Concat(new[] { "--elevation-attempt" }))
                            };
                            Process.Start(psi);
                            return; // exit current (non-elevated) instance
                        }
                        catch (Win32Exception wx) when (wx.NativeErrorCode == 1223)
                        {
                            // User canceled UAC; continue non-elevated
                            Log.Info("Elevation attempt canceled by user - continuing non-elevated.");
                        }
                        catch (Exception exElevate)
                        {
                            Log.Info("Failed to restart elevated: {0} - continuing non-elevated.", exElevate.Message);
                        }
                    }
                }
                else
                {
                    Log.Info("Running elevated (administrator).");
                }
            }
            catch (Exception elevEx)
            {
                Log.Info("Elevation check error: {0}", elevEx.Message);
            }

            Log.Info("WindowMagic starting up...");
            Log.Debug("Debug message: Application initialization");
            Log.Debug("Trace message: Detailed startup information");

            using (PersistentWindowProcessor pwp = new PersistentWindowProcessor())
            {
                pwp.Start();

                using (SystrayForm systrayForm = new SystrayForm(pwp))
                {
                    // Show the form to trigger the Load event, then it will hide itself
                    systrayForm.Show();
                    Application.Run();
                }
            }

            Log.Info("WindowMagic shutting down.");
            Log.Debug("Debug message: Application shutdown complete");
            }
            catch (Exception ex)
            {
                try
                {
                    Log.Info("💥 FATAL ERROR in Main: {0}", ex);
                    MessageBox.Show($"A fatal error occurred in WindowMagic:\n\n{ex.Message}\n\nCheck the log files for more details.", 
                        "WindowMagic Fatal Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch
                {
                    // Last resort - even logging failed
                    MessageBox.Show($"A fatal error occurred: {ex.Message}", "WindowMagic Fatal Error", 
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static bool IsRunningAsAdmin()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            try
            {
                Log.Info("💥 THREAD EXCEPTION: {0}", e.Exception);
                MessageBox.Show($"An unhandled thread exception occurred:\n\n{e.Exception.Message}\n\nThe application will continue running.", 
                    "WindowMagic Thread Exception", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch
            {
                // Ignore exceptions in exception handler
            }
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                Log.Info("💥 UNHANDLED EXCEPTION (Terminating: {0}): {1}", e.IsTerminating, e.ExceptionObject);
                if (e.IsTerminating)
                {
                    MessageBox.Show($"A fatal unhandled exception occurred:\n\n{e.ExceptionObject}\n\nThe application will exit.", 
                        "WindowMagic Fatal Exception", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch
            {
                // Ignore exceptions in exception handler
            }
        }

        private static void ProcessCommandLineArgs(string[] args)
        {
            // Check for help first, before any other processing
            if (args.Contains("--help") || args.Contains("-h") || args.Contains("/?"))
            {
                ShowHelp();
                Environment.Exit(0);
            }

            // Apply command line arguments to logging configuration
            LoggingConfig.Instance.ApplyCommandLineArgs(args);
            
            // Log the initialization
            Log.Debug("WindowMagic configuration initialized");
            Log.Debug("Log level: {0}", LoggingConfig.Instance.LogLevel);
            if (LoggingConfig.Instance.EnableFileLogging)
            {
                Log.Debug("File logging enabled");
            }
            if (LoggingConfig.Instance.EnableDebugConsoleLogging)
            {
                Log.Debug("Debug console logging enabled");
            }
        }

        private static void ShowHelp()
        {
            var helpText = @"WindowMagic - Window Layout Manager

Usage: WindowMagic.exe [options]

Options:
  -f, --log-to-file      Enable file logging to logs/ directory
  -d, --debug-console    Enable debug console logging (VSCode Debug Console)
  -h, --help             Show this help message

Configuration:
  appsettings.json   Configuration file for logging and other settings
  
Log Levels (set in config file):
  - Off:   No logging (silent operation)
  - Info:  Basic operational messages (default)
  - Debug: Detailed diagnostic information
  
Logging Behavior:
  - Log level is controlled by appsettings.json
  - Use --log-to-file for persistent file logging
  - Use --debug-console for VSCode Debug Console output
  - Configuration is saved automatically when changed in UI
  
Log Window:
  - Access via system tray right-click menu
  - Shows real-time log messages based on current log level
  - Use log level selector (Off/Info/Debug) to change level
  - Changes are saved automatically to config file";

            // Windows Forms app - always use MessageBox for help
            MessageBox.Show(helpText, "WindowMagic Help", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
