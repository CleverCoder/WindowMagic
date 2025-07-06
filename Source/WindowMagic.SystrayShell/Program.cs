using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using WindowMagic.Common;
using WindowMagic.Common.Diagnostics;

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

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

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

        private static void ProcessCommandLineArgs(string[] args)
        {
            if (args.Contains("--enable-logging") || args.Contains("-l"))
            {
                Log.LoggingEnabled = true;
                Log.Write("In-memory logging enabled");
            }
            else if (args.Contains("--log-to-file") || args.Contains("-f"))
            {
                Log.LoggingEnabled = true;
                Log.EnableFileLogging();
                Log.Write("File logging enabled");
            }
            else if (args.Contains("--console") || args.Contains("-c"))
            {
                Log.LoggingEnabled = true;
                Environment.SetEnvironmentVariable("WINDOWMAGIC_LOG_TO_CONSOLE", "true");
                Log.Write("Console logging enabled");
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
  -l, --enable-logging Enable in-memory logging (for log window)
  -f, --log-to-file    Enable logging with file output (logs/WindowMagic-[date].log)
  -c, --console        Enable logging with console output
  -h, --help           Show this help message

Environment Variables:
  WINDOWMAGIC_LOG_TO_CONSOLE   Set to 'true' to enable console logging
  WINDOWMAGIC_ENABLE_LOGGING   Set to 'true' to enable in-memory logging

Logging Behavior:
  - Default: No logging in release builds (silent operation)
  - Debug builds: In-memory logging enabled by default
  - Use --enable-logging for in-memory logging (visible in log window)
  - Use --log-to-file for persistent file logging
  - Use --console for console output (useful for debugging)";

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
