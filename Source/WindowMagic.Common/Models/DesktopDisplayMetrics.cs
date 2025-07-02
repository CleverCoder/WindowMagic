using System.Collections.Generic;
using System.Linq;
using WindowMagic.Common.WinApiBridge;

namespace WindowMagic.Common.Models
{
    public class DesktopDisplayMetrics
    {
        public static DesktopDisplayMetrics AcquireMetrics()
        {
            DesktopDisplayMetrics metrics = new DesktopDisplayMetrics();

            var displays = Display.GetDisplays();
            int displayId = 0;
            foreach (var display in displays)
            {
                metrics.SetMonitor(displayId++, display);
            }
            return metrics;
        }

        private Dictionary<int, Display> monitorResolutions = new Dictionary<int, Display>();

        public int NumberOfDisplays { get { return monitorResolutions.Count; } }

        public void SetMonitor(int id, Display display)
        {
            if (!monitorResolutions.ContainsKey(id) ||
                monitorResolutions[id].ScreenWidth != display.ScreenWidth ||
                monitorResolutions[id].ScreenHeight != display.ScreenHeight)
            {
                monitorResolutions[id] = display; // Fixed: Use indexer assignment instead of Add()
                BuildKey();
            }
        }

        private void BuildKey()
        {
            List<string> keySegments = new List<string>();
            // Sort by position and resolution instead of device name to handle GPU driver reassignments
            foreach (var entry in monitorResolutions.OrderBy(row => row.Value.Left).ThenBy(row => row.Value.Top))
            {
                // Use position and resolution only, ignore device name for better stability
                keySegments.Add(string.Format("[Pos:{0}x{1} Res:{2}x{3}]",
                    entry.Value.Left, entry.Value.Top, entry.Value.ScreenWidth, entry.Value.ScreenHeight));
            }
            key = string.Join(",", keySegments);
        }

        private string key;
        public string Key
        {
            get
            {
                return key;
            }
        }

        public override bool Equals(object obj)
        {
            var other = obj as DesktopDisplayMetrics;
            if (other == null)
            {
                return false;
            }
            return this.Key == other.key;
        }

        public override int GetHashCode()
        {
            return key.GetHashCode();
        }

        public int GetHashCode(DesktopDisplayMetrics obj)
        {
            return obj.key.GetHashCode();
        }
    }
}
