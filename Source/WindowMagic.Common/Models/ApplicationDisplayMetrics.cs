using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common.Models
{
    public class ApplicationDisplayMetrics
    {
        public IntPtr HWnd { get; set; }
        public uint ProcessId { get; set; }
        public string ApplicationName { get; set; }
        public RECT ScreenPosition { get; set; }
        public WindowPlacement WindowPlacement { get; set; }
        // try recover sudden WindowPlacement change when ScreenPosition remains the same
        public bool RecoverWindowPlacement { get; set; }

    // Captured monitor identity (device name) and bounds at the time of capture. Used to
    // disambiguate which physical display a rectangle belongs to when coordinates could
    // map to multiple layouts (e.g. after reordering / DPI changes) and to detect spanning.
    public string MonitorDeviceName { get; set; }
    public RECT MonitorBounds { get; set; }

        /// <summary>
        /// Generates a stable identity key for a window.
        /// Format: PIDHEX.HWNDHEX
        /// Rationale:
        ///   - HWND values are reused quickly after destruction; including the PID prevents cross-process collisions.
        ///   - ProcessId should always be available for real application windows; upstream code now skips windows where it is 0.
        ///   - Application name is intentionally excluded to avoid instability if it changes (rare) and to keep the key minimal.
        ///   - If a zero PID ever slips through, the fallback is the raw HWND hex (legacy behavior) but this is treated as a warning case.
        /// </summary>
        public static string GetKey(IntPtr hWnd, uint processId)
        {
            var hwndHex = ((long)hWnd).ToString("X8");
            if (processId == 0)
                return hwndHex; // should be rare; upstream filters windows with unknown PID

            var pidHex = processId.ToString("X");
            return string.Concat(pidHex, ".", hwndHex);
        }
        public string Key
        {
            get { return GetKey(HWnd, ProcessId); }
        }

        public bool EqualPlacement(ApplicationDisplayMetrics other)
        {
            return this.WindowPlacement.NormalPosition.Equals(other.WindowPlacement.NormalPosition) &&
                   this.WindowPlacement.ShowCmd == other.WindowPlacement.ShowCmd;
        }

        public override string ToString()
        {
            return string.Format("{0}.{1} {2}", ProcessId, HWnd.ToString("X8"), ApplicationName);
        }
    }
}
