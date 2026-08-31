using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32;

namespace WindowMagic.Common.Configuration
{
    public class WindowMagicApplicationSettings
    {
        public bool LaunchAtStartup { get; set; } = false;
    }

    public class ApplicationConfig
    {
        private static ApplicationConfig _instance;
        private static readonly object _lock = new object();
        private static IConfiguration _configuration;
        private WindowMagicApplicationSettings _settings;
        private static bool _isInitialized = false;

        // Registry key for startup configuration
        private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "WindowMagic";

        public static bool IsInitialized => _isInitialized;

        public static ApplicationConfig Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new ApplicationConfig();
                        }
                    }
                }
                return _instance;
            }
        }

        public static void Initialize(IConfiguration configuration)
        {
            _configuration = configuration;
            _instance = new ApplicationConfig();
            _isInitialized = true;
        }

        public static void InitializeWithDefaults()
        {
            _configuration = null;
            _instance = new ApplicationConfig();
            _isInitialized = true;
        }

        private ApplicationConfig()
        {
            LoadConfiguration();
        }

        private void LoadConfiguration()
        {
            try
            {
                if (_configuration != null)
                {
                    _settings = _configuration.GetSection("WindowMagic:Application").Get<WindowMagicApplicationSettings>() 
                               ?? new WindowMagicApplicationSettings();
                }
                else
                {
                    _settings = new WindowMagicApplicationSettings();
                }

                // Sync with actual registry state on load
                _settings.LaunchAtStartup = IsInStartupRegistry();
            }
            catch (Exception)
            {
                _settings = new WindowMagicApplicationSettings();
            }
        }

        public WindowMagicApplicationSettings Settings => _settings;

        /// <summary>
        /// Gets whether the application is currently set to launch at startup
        /// </summary>
        public bool IsLaunchAtStartupEnabled => _settings.LaunchAtStartup;

        /// <summary>
        /// Sets whether the application should launch at startup
        /// </summary>
        /// <param name="enabled">True to enable startup, false to disable</param>
        /// <returns>True if the operation was successful</returns>
        public bool SetLaunchAtStartup(bool enabled)
        {
            try
            {
                if (enabled)
                {
                    return AddToStartupRegistry();
                }
                else
                {
                    return RemoveFromStartupRegistry();
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Checks if the application is currently in the startup registry
        /// </summary>
        private bool IsInStartupRegistry()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, false))
                {
                    if (key != null)
                    {
                        var value = key.GetValue(StartupValueName) as string;
                        return !string.IsNullOrEmpty(value);
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Adds the application to the startup registry
        /// </summary>
        private bool AddToStartupRegistry()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (key != null)
                    {
                        var executablePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        // For .NET Core/.NET 5+ published apps, get the actual executable path
                        var exePath = executablePath.Replace(".dll", ".exe");
                        if (!System.IO.File.Exists(exePath))
                        {
                            // Fallback to the main executable in the same directory
                            var directory = System.IO.Path.GetDirectoryName(executablePath);
                            exePath = System.IO.Path.Combine(directory, "WindowMagic.exe");
                        }

                        key.SetValue(StartupValueName, $"\"{exePath}\"");
                        _settings.LaunchAtStartup = true;
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Removes the application from the startup registry
        /// </summary>
        private bool RemoveFromStartupRegistry()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (key != null)
                    {
                        var value = key.GetValue(StartupValueName);
                        if (value != null)
                        {
                            key.DeleteValue(StartupValueName, false);
                        }
                        _settings.LaunchAtStartup = false;
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Refreshes the configuration from the current state
        /// </summary>
        public void Refresh()
        {
            LoadConfiguration();
        }
    }
}
