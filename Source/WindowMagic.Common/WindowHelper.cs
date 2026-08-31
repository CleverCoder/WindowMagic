using System;
using System.Collections.Generic;
using System.Linq;
using WindowMagic.Common.Diagnostics;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    static class WindowHelper
    {

        public static IEnumerable<SystemWindow> CaptureWindowsOfInterest()
        {
            var allWindows = SystemWindow.AllToplevelWindows.ToList();
            Log.Write($"DEBUG: Found {allWindows.Count} total top-level windows");

            // Find some windows that would be considered "application windows" for debugging
            var appWindows = allWindows.Where(w => {
                try {
                    return w.Visible &&
                           !w.IsChildWindow &&
                           w.HasTaskbarButton &&
                           w.IsEnabled &&
                           !string.IsNullOrWhiteSpace(w.Title);
                }
                catch { return false; }
            }).Take(10).ToList();

            if (appWindows.Any())
            {
                Log.Write($"DEBUG: Sample app windows ({appWindows.Count} found):");
                foreach (var window in appWindows)
                {
                    Log.Write($"  - '{window.Title}' (Class: {window.ClassName})");
                }
            }
            else
            {
                Log.Write("DEBUG: No application windows found!");
            }

            var interestingWindows = allWindows.Where(IsWindowOfInterest).ToList();
            Log.Write($"DEBUG: Filtered to {interestingWindows.Count} windows of interest");

            if (interestingWindows.Count > 0)
            {
                Log.Write($"DEBUG: Windows of interest ({interestingWindows.Count} included):");
                foreach (var window in interestingWindows)
                {
                    try
                    {
                        var rect = window.Position;
                        var width = rect.Right - rect.Left;
                        var height = rect.Bottom - rect.Top;
                        Log.Write($"  - '{window.Title}' (Class: {window.ClassName}, Size: {width}x{height})");
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"  - Error reading window info: {ex.Message}");
                    }
                }
            }

            return interestingWindows;
        }

        private static bool IsWindowOfInterest(SystemWindow window)
        {
            try
            {
                // Basic validity checks
                if (window?.HWnd == IntPtr.Zero)
                    return false;

                // Must be visible
                if (!window.Visible)
                    return false;

                // Must be enabled (not disabled by another window)
                if (!window.IsEnabled)
                    return false;

                // Exclude child windows (these are controls within applications)
                if (window.IsChildWindow)
                    return false;

                // Exclude tool windows (tooltips, floating toolbars, etc.)
                if (window.IsToolWindow)
                    return false;

                // Exclude windows that explicitly don't want activation
                if (window.IsNoActivate)
                    return false;

                // Must either be explicitly marked as an app window OR have no parent
                // This catches main application windows
                if (!window.HasTaskbarButton)
                    return false;

                // Check if minimized for logging purposes, but don't exclude
                var windowPlacement = new WindowPlacement();
                User32.GetWindowPlacement(window.HWnd, ref windowPlacement);

                if (windowPlacement.ShowCmd == ShowWindowCommands.ShowMinimized)
                {
                    // Include minimized windows - WindowPlacement.NormalPosition has the correct restore metrics
                    Log.Write($"DEBUG: Including minimized window '{window.Title}' - will use WindowPlacement.NormalPosition for restoration");
                }

                // DWM cloaked check (hidden by Windows itself)
                if (IsWindowCloaked(window.HWnd))
                {
                    //Log.Write($"DEBUG: Excluded '{window.Title}' - window cloaked");
                    return false;
                }

                // Exclude known system class names that shouldn't be managed
                var className = window.ClassName;
                if (IsSystemClassName(className))
                {
                    //Log.Write($"DEBUG: Excluded '{window.Title}' - system class ({className})");
                    return false;
                }

                var rect = window.Position;
                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                Log.Write($"DEBUG: Including '{window.Title}' (Class: {className}, Size: {width}x{height})");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"DEBUG: Excluded window - exception during filtering: {ex.Message}");
                return false;
            }
        }

        private static bool IsSystemClassName(string className)
        {
            if (string.IsNullOrEmpty(className))
                return false;

            // Only exclude a few truly problematic window classes that slip through other filters
            // Most system windows are already filtered out by HasTaskbarButton, IsChildWindow, etc.
            return className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||     // Taskbar
                   className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||          // Desktop
                   className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase);            // Desktop worker
        }

        private static bool IsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                var result = DwmApi.DwmGetWindowAttribute(
                    hwnd,
                    (int)DwmApi.DWMWINDOWATTRIBUTE.DWMWA_CLOAKED,
                    out IntPtr cloakedValue,
                    sizeof(int));

                // Result is 0 for success in DWM API
                if (result != 0)
                    return false;

                var cloakedReason = (DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON)cloakedValue.ToInt32();

                bool isCloaked = cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_APP) ||
                                cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_INHERITED) ||
                                cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_SHELL);

                // Cloaked windows are typically:
                // - UWP app background containers (CLOAKED_SHELL)
                // - Windows hidden by the application itself (CLOAKED_APP)
                // - Child windows inheriting cloaked state (CLOAKED_INHERITED)
                // - System background processes and invisible service windows
                // These are usually not user-visible and don't need position management

                // Only log cloaked windows if they have meaningful titles (rare but useful for debugging)
                if (isCloaked)
                {
                    try
                    {
                        var window = new SystemWindow(hwnd);
                        if (!string.IsNullOrWhiteSpace(window.Title) && window.Title.Length > 3)
                        {
                            string reasonText = "";
                            if (cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_APP))
                                reasonText += "APP ";
                            if (cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_SHELL))
                                reasonText += "SHELL ";
                            if (cloakedReason.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_INHERITED))
                                reasonText += "INHERITED ";

                            Log.Write($"DEBUG: Excluded cloaked window '{window.Title}' - DWM hidden ({reasonText.Trim()})");
                        }
                        // Silently exclude cloaked windows with no title or very short titles
                        // These are typically system background processes that don't need logging
                    }
                    catch
                    {
                        // Silently exclude - if we can't even get window info, it's definitely not user-manageable
                    }
                }

                return isCloaked;
            }
            catch
            {
                // If DWM query fails, assume not cloaked
                return false;
            }
        }
    }
}
