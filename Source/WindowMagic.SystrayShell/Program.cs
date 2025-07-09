using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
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

            Log.Write("WindowMagic starting up...");
            Log.Write("Debug message: Application initialization");
            Log.Write("Trace message: Detailed startup information");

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

            Log.Write("WindowMagic shutting down.");
            Log.Write("Debug message: Application shutdown complete");
            }
            catch (Exception ex)
            {
                try
                {
                    Log.Write("💥 FATAL ERROR in Main: {0}", ex);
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

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            try
            {
                Log.Write("💥 THREAD EXCEPTION: {0}", e.Exception);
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
                Log.Write("💥 UNHANDLED EXCEPTION (Terminating: {0}): {1}", e.IsTerminating, e.ExceptionObject);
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
            // Apply command line arguments to logging configuration
            LoggingConfig.Instance.ApplyCommandLineArgs(args);
            
            // Log the initialization
            Log.Write("WindowMagic configuration initialized");
            if (LoggingConfig.Instance.EnableInMemoryLogging)
            {
                Log.Write("In-memory logging enabled");
            }
            if (LoggingConfig.Instance.EnableFileLogging)
            {
                Log.Write("File logging enabled");
            }
            if (LoggingConfig.Instance.EnableDebugConsoleLogging)
            {
                Log.Write("Debug console logging enabled");
            }

            if (args.Contains("--help") || args.Contains("-h") || args.Contains("/?"))
            {
                ShowHelp();
                Environment.Exit(0);
            }
        }

        private static void ShowHelp()
        {
            var helpText = @"WindowMagic - Window Layout Manager

Usage: WindowMagic.exe [options]

Options:
  -l, --enable-logging   Enable in-memory logging (visible in log window)
  -f, --log-to-file      Enable both in-memory and file logging
  -d, --debug-console    Enable debug console logging (VSCode Debug Console)
  -v, --verbose          Enable verbose logging (DEBUG level)
  -s, --silent           Disable all logging
  -h, --help             Show this help message

Configuration:
  WindowMagic.config.json   Configuration file for logging and other settings
  
Logging Behavior:
  - Default (Release): No logging (silent operation)
  - Default (Debug): In-memory and debug console logging enabled
  - Use --enable-logging to enable in-memory logging (visible in log window)
  - Use --log-to-file for persistent file logging in logs/ directory
  - Use --debug-console for VSCode Debug Console output
  - Configuration is saved in WindowMagic.config.json
  
Log Window:
  - Shows logs based on configuration settings
  - Displays all messages collected since startup if logging is enabled
  - Enable logging in config file or via command line to see messages";

            try
            {
                // Try to write to console first
                Console.WriteLine(helpText);
            }
            catch
            {
                // If console is not available, fall back to MessageBox
                MessageBox.Show(helpText, "WindowMagic Help", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
