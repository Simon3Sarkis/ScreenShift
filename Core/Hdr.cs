using ScreenShift.Native;
using static ScreenShift.Native.DisplayConfigApi;

namespace ScreenShift.Core;

public sealed record HdrScreen(LUID Adapter, uint TargetId, string Name, string DevicePath, bool Supported, bool Enabled);

/// <summary>Windows' own "Use HDR" switch, per screen (the same thing Settings &gt; Display &gt; HDR flips).</summary>
public static class Hdr
{
    /// <summary>The screens that are on right now, with their HDR state.</summary>
    public static List<HdrScreen> ActiveScreens()
    {
        var list = new List<HdrScreen>();
        try
        {
            var (paths, _) = Query(QDC_ONLY_ACTIVE_PATHS);
            foreach (var p in paths)
            {
                var t = p.targetInfo;
                if (list.Any(x => x.Adapter.Equals(t.adapterId) && x.TargetId == t.id)) continue;
                var (name, dev) = GetTargetName(t.adapterId, t.id);
                var (sup, en) = GetHdr(t.adapterId, t.id);
                list.Add(new HdrScreen(t.adapterId, t.id, name.Length > 0 ? name : "Display", dev, sup, en));
            }
        }
        catch (Exception ex) { Log.Write("HDR lookup failed: " + ex.Message); }
        return list;
    }

    /// <summary>True when at least one screen that is on has HDR turned on.</summary>
    public static bool AnyOn => ActiveScreens().Any(s => s.Supported && s.Enabled);

    public static bool AnySupported => ActiveScreens().Any(s => s.Supported);

    /// <summary>
    /// Turns HDR on or off. <paramref name="devicePaths"/> limits it to those screens (empty = every HDR screen).
    /// Returns the screens whose state actually changed, so the caller can put them back later.
    /// </summary>
    public static List<HdrScreen> Set(bool on, IReadOnlyCollection<string>? devicePaths = null)
    {
        var changed = new List<HdrScreen>();
        foreach (var s in ActiveScreens())
        {
            if (!s.Supported || s.Enabled == on) continue;
            if (devicePaths is { Count: > 0 } && !devicePaths.Contains(s.DevicePath, StringComparer.OrdinalIgnoreCase)) continue;
            if (SetHdr(s.Adapter, s.TargetId, on)) changed.Add(s);
            else Log.Write($"Could not turn HDR {(on ? "on" : "off")} on {s.Name}");
        }
        return changed;
    }

    /// <summary>Puts HDR back on the given screens (by device path) to the given state.</summary>
    public static void Restore(IEnumerable<string> devicePaths, bool on)
    {
        var want = devicePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (want.Count > 0) Set(on, want);
    }
}
