using System.Runtime.InteropServices;

namespace ScreenShift.Native;

/// <summary>
/// Per-screen "Scale" (100 %, 125 %, 150 % …), the setting under Settings &gt; Display. Windows has no public API for it;
/// this is the same DisplayConfig request the Settings app sends (packet types -3 get / -4 set), widely used by
/// display tools. Values are steps relative to the screen's recommended scale.
/// </summary>
public static unsafe class DpiScale
{
    public static readonly int[] Steps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    [StructLayout(LayoutKind.Sequential)]
    struct Get { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public int minScaleRel, curScaleRel, maxScaleRel; }

    [StructLayout(LayoutKind.Sequential)]
    struct Set { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public int scaleRel; }

    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(void* packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(void* packet);

    public readonly record struct Info(int Current, int Recommended, int Max)
    {
        public IEnumerable<int> Options { get { int max = Max; return Steps.Where(s => s <= max); } }
    }

    /// <summary>Scale of a source (adapter + source id, from an active path). Null if Windows doesn't answer.</summary>
    public static Info? Read(LUID adapter, uint sourceId)
    {
        var g = new Get();
        g.header = new() { type = unchecked((uint)-3), size = (uint)sizeof(Get), adapterId = adapter, id = sourceId };
        if (DisplayConfigGetDeviceInfo(&g) != 0) return null;
        int rec = Math.Abs(g.minScaleRel);   // the lowest step (100 %) is minScaleRel steps below the recommended one
        int cur = Math.Clamp(rec + g.curScaleRel, 0, Steps.Length - 1);
        int max = Math.Clamp(rec + g.maxScaleRel, 0, Steps.Length - 1);
        return new Info(Steps[cur], Steps[Math.Clamp(rec, 0, Steps.Length - 1)], Steps[max]);
    }

    public static bool Write(LUID adapter, uint sourceId, int percent)
    {
        var info = Read(adapter, sourceId);
        if (info == null) return false;
        int want = Array.IndexOf(Steps, percent), rec = Array.IndexOf(Steps, info.Value.Recommended);
        if (want < 0 || rec < 0) return false;
        var s = new Set();
        s.header = new() { type = unchecked((uint)-4), size = (uint)sizeof(Set), adapterId = adapter, id = sourceId };
        s.scaleRel = want - rec;
        return DisplayConfigSetDeviceInfo(&s) == 0;
    }
}
