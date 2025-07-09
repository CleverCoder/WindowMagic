using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowMagic.Common.WinApiBridge
{
    public class SystemWindow
    {
        private readonly IntPtr hwnd;
        private WindowInfo windowInfo;
        private Process process;
        private string title;
        private string className;

        public IntPtr HWnd => hwnd;

        public SystemWindow(IntPtr hwnd)
        {
            this.hwnd = hwnd;
            this.windowInfo = new WindowInfo();
            this.windowInfo.Size = (uint)Marshal.SizeOf(typeof(WindowInfo));
        }

        public Process Process
        {
            get
            {
                if (process == null)
                {
                    uint processId;
                    NativeMethods.GetWindowThreadProcessId(hwnd, out processId);
                    try
                    {
                        process = Process.GetProcessById((int)processId);
                    }
                    catch (ArgumentException)
                    {
                        // Process might have exited
                        process = null;
                    }
                }
                return process;
            }
        }

        public string Title
        {
            get
            {
                if (title == null)
                {
                    int length = NativeMethods.GetWindowTextLength(hwnd);
                    if (length > 0)
                    {
                        StringBuilder sb = new StringBuilder(length + 1);
                        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
                        title = sb.ToString();
                    }
                    else
                    {
                        title = string.Empty;
                    }
                }
                return title;
            }
        }

        public string ClassName
        {
            get
            {
                if (className == null)
                {
                    StringBuilder sb = new StringBuilder(256);
                    NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
                    className = sb.ToString();
                }
                return className;
            }
        }

        public bool Visible
        {
            get { return NativeMethods.IsWindowVisible(hwnd); }
        }

        public RECT Position
        {
            get
            {
                RECT rect = new RECT();
                NativeMethods.GetWindowRect(hwnd, ref rect);
                return rect;
            }
        }

        public SystemWindow Parent
        {
            get
            {
                IntPtr parentHwnd = NativeMethods.GetParent(hwnd);
                return parentHwnd != IntPtr.Zero ? new SystemWindow(parentHwnd) : null;
            }
        }

        public static IEnumerable<SystemWindow> AllToplevelWindows
        {
            get
            {
                var windows = new List<SystemWindow>();
                NativeMethods.EnumWindows(
                    (hwnd, lParam) =>
                    {
                        windows.Add(new SystemWindow(hwnd));
                        return true;
                    },
                    IntPtr.Zero);
                return windows;
            }
        }

        private static class NativeMethods
        {
            public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

            [DllImport("user32.dll")]
            public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

            [DllImport("user32.dll", CharSet = CharSet.Auto)]
            public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

            [DllImport("user32.dll")]
            public static extern int GetWindowTextLength(IntPtr hWnd);

            [DllImport("user32.dll", CharSet = CharSet.Auto)]
            public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

            [DllImport("user32.dll")]
            public static extern bool IsWindowVisible(IntPtr hWnd);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool GetWindowRect(IntPtr hWnd, ref RECT lpRect);

            [DllImport("user32.dll")]
            public static extern IntPtr GetParent(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

            [DllImport("user32.dll")]
            public static extern long GetWindowLong(IntPtr hWnd, int nIndex);

            [DllImport("user32.dll")]
            public static extern bool IsWindowEnabled(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern bool IsIconic(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern bool IsZoomed(IntPtr hWnd);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowInfo
        {
            public uint Size;
            public RECT Window;
            public RECT Client;
            public uint Style;
            public uint ExStyle;
            public uint WindowStatus;
            public uint BorderX;
            public uint BorderY;
            public ushort AtomWindowType;
            public ushort CreatorVersion;
        }

        // Window style constants
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        
        // Window styles
        public const long WS_VISIBLE = 0x10000000L;
        public const long WS_MINIMIZE = 0x20000000L;
        public const long WS_CHILD = 0x40000000L;
        public const long WS_POPUP = 0x80000000L;
        
        // Extended window styles
        public const long WS_EX_TOOLWINDOW = 0x00000080L;
        public const long WS_EX_APPWINDOW = 0x00040000L;
        public const long WS_EX_NOACTIVATE = 0x08000000L;

        // Additional properties for better window identification
        public long WindowStyle
        {
            get { return NativeMethods.GetWindowLong(hwnd, GWL_STYLE); }
        }

        public long ExtendedWindowStyle
        {
            get { return NativeMethods.GetWindowLong(hwnd, GWL_EXSTYLE); }
        }

        public bool IsEnabled
        {
            get { return NativeMethods.IsWindowEnabled(hwnd); }
        }

        public bool IsMinimized
        {
            get { return NativeMethods.IsIconic(hwnd); }
        }

        public bool IsMaximized
        {
            get { return NativeMethods.IsZoomed(hwnd); }
        }

        public bool IsChildWindow
        {
            get { return (WindowStyle & WS_CHILD) != 0; }
        }

        public bool IsToolWindow
        {
            get { return (ExtendedWindowStyle & WS_EX_TOOLWINDOW) != 0; }
        }

        public bool IsAppWindow
        {
            get { return (ExtendedWindowStyle & WS_EX_APPWINDOW) != 0; }
        }

        public bool IsNoActivate
        {
            get { return (ExtendedWindowStyle & WS_EX_NOACTIVATE) != 0; }
        }

        public bool HasTaskbarButton
        {
            get
            {
                // Window should appear in taskbar if:
                // 1. It's not a tool window AND
                // 2. Either it's explicitly marked as app window OR it has no parent
                return !IsToolWindow && (IsAppWindow || Parent == null);
            }
        }
    }
}
