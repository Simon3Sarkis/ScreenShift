using System.ComponentModel;
using ScreenShift.Core.Color;
using ScreenShift.Native;
using static ScreenShift.Native.DisplayConfigApi;

namespace ScreenShift.Core;

/// <summary>One connected screen as the layout editor sees it (live state, then edited).</summary>
public sealed class ScreenConfig
{
    public LUID Adapter;
    public uint TargetId;
    public string Name = "", DevicePath = "", GpuName = "";
    public bool Virtual;

    public bool Active, Primary;
    public int X, Y;
    /// <summary>Mode size, unrotated (e.g. 3840×2160 even when turned to portrait). 0 = let Windows pick.</summary>
    public int Width, Height;
    public int Hz;
    /// <summary>0 landscape, 1 portrait, 2 landscape flipped, 3 portrait flipped.</summary>
    public int Orientation;
    public int Scale = 100, ScaleRecommended = 100, ScaleMax = 100;
    public bool HdrSupported, Hdr;

    public ColorSetting Color = new();
    public ColorCaps? ColorCaps;
    public ColorState? ColorNow;
    public string? ColorWhyNot, Signal;
    public List<DisplayMode> Modes = [];

    // Live source of an active screen
    public LUID SourceAdapter;
    public uint SourceId;
    public string? Gdi;

    public int BoundsWidth => (Orientation is 1 or 3 ? Height : Width) is > 0 and var w ? w : 1920;
    public int BoundsHeight => (Orientation is 1 or 3 ? Width : Height) is > 0 and var h ? h : 1080;
    public string Key => $"{Adapter.Value}:{TargetId}";

    public ScreenConfig Clone()
    {
        var c = (ScreenConfig)MemberwiseClone();
        c.Color = new ColorSetting { DevicePath = Color.DevicePath, Name = Color.Name, Format = Color.Format, Range = Color.Range, Depth = Color.Depth };
        return c;
    }
}

/// <summary>Reads every connected screen and applies an edited layout: which screens are on, where, mode, scale, HDR, color.</summary>
public static class DisplayLayout
{
    public static List<ScreenConfig> Read()
    {
        var list = new List<ScreenConfig>();
        var (all, _) = Query(QDC_ALL_PATHS);
        foreach (var p in all)
        {
            var t = p.targetInfo;
            if (t.targetAvailable == 0) continue;
            var existing = list.FirstOrDefault(s => s.Adapter.Equals(t.adapterId) && s.TargetId == t.id);
            bool active = (p.flags & PATH_ACTIVE) != 0;
            if (existing != null && (!active || existing.Active)) continue;
            if (existing != null) list.Remove(existing);   // prefer the active path for this screen

            var (name, dev) = GetTargetName(t.adapterId, t.id);
            var s = new ScreenConfig
            {
                Adapter = t.adapterId, TargetId = t.id, Name = name.Length > 0 ? name : "Display", DevicePath = dev,
                Virtual = t.outputTechnology == 17, Active = active,
            };
            (s.HdrSupported, s.Hdr) = GetHdr(t.adapterId, t.id);
            s.Color = new ColorSetting { DevicePath = dev, Name = s.Name };
            if (active) FillActive(s, p);
            list.Add(s);
        }

        // Screens that are off get a spot to the right of the others, so they can be dragged in.
        int right = list.Where(s => s.Active).Select(s => s.X + s.BoundsWidth).DefaultIfEmpty(0).Max();
        foreach (var s in list.Where(s => !s.Active))
        {
            s.X = right; s.Y = 0;   // Width/Height stay 0: Windows picks the mode it remembers when it's turned on
            right += s.BoundsWidth;
        }
        // Stable order: left to right as on the desk, screens that are off last.
        return list.OrderBy(s => s.Active ? 0 : 1).ThenBy(s => s.X).ThenBy(s => s.Y).ToList();
    }

    static void FillActive(ScreenConfig s, DISPLAYCONFIG_PATH_INFO p)
    {
        s.SourceAdapter = p.sourceInfo.adapterId;
        s.SourceId = p.sourceInfo.id;
        s.Gdi = GetSourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id);
        if (Gdi.Current(s.Gdi) is { } dm)
        {
            s.X = dm.dmPosition.X; s.Y = dm.dmPosition.Y;
            s.Orientation = (int)dm.dmDisplayOrientation;
            bool portrait = s.Orientation is 1 or 3;
            s.Width = (int)(portrait ? dm.dmPelsHeight : dm.dmPelsWidth);
            s.Height = (int)(portrait ? dm.dmPelsWidth : dm.dmPelsHeight);
            s.Hz = (int)dm.dmDisplayFrequency;
            s.Primary = s.X == 0 && s.Y == 0;
        }
        s.Modes = Gdi.Modes(s.Gdi);
        s.GpuName = Gdi.AdapterName(s.Gdi);
        if (DpiScale.Read(s.SourceAdapter, s.SourceId) is { } dpi) { s.Scale = dpi.Current; s.ScaleRecommended = dpi.Recommended; s.ScaleMax = dpi.Max; }
        s.Signal = ColorControl.WindowsSignal(s.Adapter, s.TargetId);
        var be = ColorControl.For(s.Gdi);
        if (be == null) { s.ColorWhyNot = ColorControl.Unsupported(s.Gdi); return; }
        s.ColorCaps = be.Caps(s.Gdi);
        s.ColorNow = be.Read(s.Gdi);
        if (s.ColorNow is { Auto: false } c) { s.Color.Format = c.Format; s.Color.Range = c.Range; s.Color.Depth = c.Depth; }
    }

    /// <summary>
    /// Applies the edited layout. Order: which screens are on (one topology change), then position/mode/orientation/primary
    /// (one batched GDI change), then scale, HDR and color per screen. Each step is skipped when nothing changes, because
    /// every mode set makes screens blink (and an OLED re-sync).
    /// </summary>
    public static ApplyResult Apply(List<ScreenConfig> want)
    {
        var problems = new List<string>();
        var on = want.Where(s => s.Active).ToList();
        if (on.Count == 0) return new(ApplyStatus.Failed, "At least one screen has to stay on.");
        if (on.Count(s => s.Primary) != 1) { on.ForEach(s => s.Primary = false); on[0].Primary = true; }
        bool changed = false;

        // 1) Topology
        var (all, _) = Query(QDC_ALL_PATHS);
        var activeNow = all.Where(p => (p.flags & PATH_ACTIVE) != 0).Select(p => (p.targetInfo.adapterId.Value, p.targetInfo.id)).ToHashSet();
        var wantOn = on.Select(s => (s.Adapter.Value, s.TargetId)).ToHashSet();
        // Screens being turned on keep the mode Windows remembers for them (the editor can't list their modes yet).
        var newlyOn = on.Where(s => !activeNow.Contains((s.Adapter.Value, s.TargetId))).ToHashSet();
        foreach (var s in newlyOn) { s.Width = 0; s.Height = 0; s.Hz = 0; }
        if (!activeNow.SetEquals(wantOn))
        {
            var chosen = new List<DISPLAYCONFIG_PATH_INFO>();
            var usedSources = new HashSet<(ulong, uint)>();
            // Keep the sources of screens that stay on, then give new screens a free source on their card.
            foreach (var pass in new[] { true, false })
            foreach (var s in on)
            {
                if (chosen.Any(c => c.targetInfo.adapterId.Equals(s.Adapter) && c.targetInfo.id == s.TargetId)) continue;
                var candidates = all.Where(p => p.targetInfo.adapterId.Equals(s.Adapter) && p.targetInfo.id == s.TargetId
                                                && !usedSources.Contains((p.sourceInfo.adapterId.Value, p.sourceInfo.id)));
                var path = pass ? candidates.Where(p => (p.flags & PATH_ACTIVE) != 0).Cast<DISPLAYCONFIG_PATH_INFO?>().FirstOrDefault()
                                : candidates.OrderBy(p => p.sourceInfo.id).Cast<DISPLAYCONFIG_PATH_INFO?>().FirstOrDefault();
                if (path is not { } pp) continue;
                pp.flags |= PATH_ACTIVE;
                pp.sourceInfo.modeInfoIdx = MODE_IDX_INVALID;
                pp.targetInfo.modeInfoIdx = MODE_IDX_INVALID;
                chosen.Add(pp);
                usedSources.Add((pp.sourceInfo.adapterId.Value, pp.sourceInfo.id));
            }
            if (chosen.Count != on.Count) return new(ApplyStatus.Failed, "Windows has no free output for one of the screens (the graphics card may support fewer screens at once). Nothing was changed.");

            var arr = chosen.ToArray();
            int err = Set(arr, null, SDC_APPLY | SDC_TOPOLOGY_SUPPLIED | SDC_ALLOW_PATH_ORDER_CHANGES);
            if (err != 0)
            {
                Log.Write($"Topology-supplied apply failed ({err}); trying supplied config");
                err = Set(arr, null, SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
            }
            if (err != 0) return new(ApplyStatus.Failed, $"Windows refused to turn those screens on/off ({new Win32Exception(err).Message}). Nothing was changed.");
            changed = true;
            Thread.Sleep(1500);   // let the screens sync before setting their modes
        }

        // Re-read the live sources (new screens have one now).
        var (act, _) = Query(QDC_ONLY_ACTIVE_PATHS);
        foreach (var s in on)
        {
            var p = act.FirstOrDefault(x => x.targetInfo.adapterId.Equals(s.Adapter) && x.targetInfo.id == s.TargetId);
            if ((p.flags & PATH_ACTIVE) == 0) { problems.Add($"{s.Name} didn't turn on"); continue; }
            s.SourceAdapter = p.sourceInfo.adapterId; s.SourceId = p.sourceInfo.id;
            s.Gdi = GetSourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id);
        }
        var live = on.Where(s => s.Gdi != null).ToList();

        // 2) Position, mode, orientation, main display (primary at 0,0; Windows requires it)
        var prim = live.FirstOrDefault(s => s.Primary) ?? live.First();
        int ox = prim.X, oy = prim.Y;
        bool modesDiffer = false;
        foreach (var s in live)
        {
            var cur = Gdi.Current(s.Gdi!);
            if (cur is not { } dm) { modesDiffer = true; continue; }
            if (s.Width == 0) { bool pr = dm.dmDisplayOrientation is 1 or 3; s.Width = (int)(pr ? dm.dmPelsHeight : dm.dmPelsWidth); s.Height = (int)(pr ? dm.dmPelsWidth : dm.dmPelsHeight); }
            bool portrait = s.Orientation is 1 or 3;
            if (dm.dmPosition.X != s.X - ox || dm.dmPosition.Y != s.Y - oy || dm.dmDisplayOrientation != s.Orientation
                || dm.dmPelsWidth != (portrait ? s.Height : s.Width) || dm.dmPelsHeight != (portrait ? s.Width : s.Height)
                || (s.Hz > 0 && dm.dmDisplayFrequency != s.Hz) || (s == prim) != (dm.dmPosition.X == 0 && dm.dmPosition.Y == 0))
                modesDiffer = true;
        }
        if (modesDiffer)
        {
            foreach (var s in live.OrderBy(s => s == prim ? 0 : 1))
            {
                int r = Gdi.Stage(s.Gdi!, s.X - ox, s.Y - oy, s.Width, s.Height, s.Hz, s.Orientation, s == prim);
                if (r != 0) problems.Add($"{s.Name}: {Gdi.Describe(r)}");
            }
            int c = Gdi.Commit();
            if (c != 0) return new(ApplyStatus.Failed, $"Windows refused the new arrangement ({Gdi.Describe(c)}).");
            changed = true;
            Thread.Sleep(800);
        }

        // 3) Scale, HDR, color per screen (a screen that was just turned on keeps what Windows and the driver remember for it)
        foreach (var s in live.Where(x => !newlyOn.Contains(x)))
        {
            if (DpiScale.Read(s.SourceAdapter, s.SourceId) is { } dpi && dpi.Current != s.Scale)
            {
                if (DpiScale.Write(s.SourceAdapter, s.SourceId, s.Scale)) changed = true;
                else problems.Add($"{s.Name}: couldn't set {s.Scale}% scale");
            }
            var (sup, en) = GetHdr(s.Adapter, s.TargetId);
            if (sup && en != s.Hdr)
            {
                if (SetHdr(s.Adapter, s.TargetId, s.Hdr)) changed = true;
                else problems.Add($"{s.Name}: couldn't turn HDR {(s.Hdr ? "on" : "off")}");
            }
            var be = ColorControl.For(s.Gdi!);
            if (be != null && be.Read(s.Gdi!) is { } now && !ColorControl.Same(now, s.Color))
            {
                var err = be.Write(s.Gdi!, s.Color);
                if (err != null) problems.Add($"{s.Name} color: {err}");
                else changed = true;
            }
        }

        if (!changed && problems.Count == 0) return new(ApplyStatus.AlreadyActive, "Nothing to change.");
        if (problems.Count > 0)
        {
            Log.Write("Layout applied with problems: " + string.Join("; ", problems));
            return new(changed ? ApplyStatus.Applied : ApplyStatus.Failed, (changed ? "Applied, but " : "") + string.Join("; ", problems));
        }
        return new(ApplyStatus.Applied, "Applied.");
    }

    /// <summary>After "Revert": puts scale and color back (the layout itself is restored from the CCD snapshot).</summary>
    public static void RestoreExtras(List<ScreenConfig> before)
    {
        Thread.Sleep(800);
        var (act, _) = Query(QDC_ONLY_ACTIVE_PATHS);
        foreach (var b in before.Where(s => s.Active))
        {
            var p = act.FirstOrDefault(x => x.targetInfo.adapterId.Equals(b.Adapter) && x.targetInfo.id == b.TargetId);
            if ((p.flags & PATH_ACTIVE) == 0) continue;
            if (DpiScale.Read(p.sourceInfo.adapterId, p.sourceInfo.id) is { } dpi && dpi.Current != b.Scale)
                DpiScale.Write(p.sourceInfo.adapterId, p.sourceInfo.id, b.Scale);
            var gdi = GetSourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id);
            var be = ColorControl.For(gdi);
            if (be == null || b.ColorNow == null) continue;
            var want = b.ColorNow.Auto ? new ColorSetting() : new ColorSetting { Format = b.ColorNow.Format, Range = b.ColorNow.Range, Depth = b.ColorNow.Depth };
            if (be.Read(gdi) is { } now && !ColorControl.Same(now, want)) be.Write(gdi, want);
        }
    }
}
