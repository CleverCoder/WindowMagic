using System;
using System.Collections.Generic;
using System.Linq;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common
{
    static class WindowHelper
    {

        public static IEnumerable<SystemWindow> CaptureWindowsOfInterest()
        {
            return SystemWindow.AllToplevelWindows
                .Where(row =>
                {
                    IntPtr result;
                    var success =
                        DwmApi.DwmGetWindowAttribute(row.HWnd, (int) DwmApi.DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, out result, sizeof(int));

                    var resFlag = (DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON) result.ToInt32();
                    bool isCloaked = resFlag.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_APP) ||
                                     resFlag.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_INHERITED) ||
                                     resFlag.HasFlag(DwmApi.DWM_WINDOW_ATTR_CLOAKED_REASON.DWM_CLOAKED_SHELL);

                    // Exclude system windows and windows with empty titles
                    // These can cause false instability detection
                    return (row.Parent?.HWnd.ToInt64() ?? 0) == 0
                           && !string.IsNullOrEmpty(row.Title)
                           && !isCloaked
                           && !row.Title.Equals("Program Manager")
                           && !row.Title.Contains("Task Manager")
                           && !row.Title.Contains("Windows Shell Experience Host")
                           && !row.Title.Contains("Microsoft Text Input Application")
                           && row.Visible;
                });
        }
    }
}
