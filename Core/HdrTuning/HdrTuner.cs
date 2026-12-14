using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ScreenShift.Native;

namespace ScreenShift.Core.HdrTuning;

/// <summary>One active screen as HDR tuning sees it.</summary>
public sealed record HdrTarget(LUID Adapter, uint SourceId, uint TargetId, string Gdi, string Name, string DevicePath, bool Supported, bool On);

/// <summary>
/// Installs HDR tuning as a Windows HDR colour profile for one screen, so the graphics card applies it to everything: desktop, video and games.
/// Nothing is injected into games. The profile that was active before is remembered, built on and put back when tuning is turned off.
/// </summary>
public static unsafe class HdrTuner
{
    const int CurrentUser = 1, CptIcc = 0, HdrSubtype = 8 /*CPST_EXTENDED_DISPLAY_COLOR_MODE*/;
    const uint GetSdrWhite = 11, SetSdrWhiteType = 0xFFFFFFEE;

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool InstallColorProfileW(string? machine, string file);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UninstallColorProfileW(string? machine, string name, bool delete);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetColorDirectoryW(string? machine, char* buffer, ref uint bytes);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)] static extern int ColorProfileAddDisplayAssociation(int scope, string name, LUID adapter, uint source, bool setDefault, bool hdr);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)] static extern int ColorProfileRemoveDisplayAssociation(int scope, string name, LUID adapter, uint source, bool hdr);
    [DllImport("mscms.dll", CharSet = CharSet.Unicode)] static extern int ColorProfileSetDisplayDefaultAssociation(int scope, string name, int type, int subtype, LUID adapter, uint source);
    [DllImport("mscms.dll")] static extern int ColorProfileGetDisplayDefault(int scope, LUID adapter, uint source, int type, int subtype, out nint name);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint p);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(void* packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(void* packet);

    [StructLayout(LayoutKind.Sequential)] struct WhiteLevel { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public uint level; }
    [StructLayout(LayoutKind.Sequential)] struct WhiteLevelSet { public DISPLAYCONFIG_DEVICE_INFO_HEADER header; public uint level; public byte final; }

    static readonly object Gate = new();
    static readonly Dictionary<string, string> Applied = new(StringComparer.OrdinalIgnoreCase);   // device path -> what its installed profile was built from

    /// <summary>True while a game from the list runs (the SDR curve is then left out unless it's wanted in games too).</summary>
    public static bool GameRunning { get; set; }

    public static List<HdrTarget> Targets()
    {
        var list = new List<HdrTarget>();
        try
        {
            var (paths, _) = DisplayConfigApi.Query(DisplayConfigApi.QDC_ONLY_ACTIVE_PATHS);
            foreach (var p in paths)
            {
                var (name, dev) = DisplayConfigApi.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                var (sup, on) = DisplayConfigApi.GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
                list.Add(new(p.sourceInfo.adapterId, p.sourceInfo.id, p.targetInfo.id, DisplayConfigApi.GetSourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id),
                    name.Length > 0 ? name : "Display", dev, sup, on));
            }
        }
        catch (Exception ex) { Log.Write("HDR target lookup failed: " + ex.Message); }
        return list;
    }

    // ------------------------------------------------------------ SDR content brightness (Windows' own slider)

    /// <summary>How bright Windows shows SDR white in HDR mode, in nits (80 to 480). 0 = unknown.</summary>
    public static double SdrWhite(HdrTarget t)
    {
        var w = new WhiteLevel { header = new() { type = GetSdrWhite, size = (uint)sizeof(WhiteLevel), adapterId = t.Adapter, id = t.TargetId } };
        return DisplayConfigGetDeviceInfo(&w) == 0 ? w.level * 80 / 1000.0 : 0;
    }

    /// <summary>Same as "SDR content brightness" in Windows Settings (Microsoft doesn't document this call).</summary>
    public static bool SetSdrWhite(HdrTarget t, double nits)
    {
        var w = new WhiteLevelSet { header = new() { type = SetSdrWhiteType, size = (uint)sizeof(WhiteLevelSet), adapterId = t.Adapter, id = t.TargetId }, level = (uint)Math.Round(Math.Clamp(nits, 80, 480) * 1000 / 80), final = 1 };
        int r = DisplayConfigSetDeviceInfo(&w);
        if (r != 0) Log.Write($"SDR brightness on {t.Name} failed: {r}");
        return r == 0;
    }

    // ------------------------------------------------------------ profiles

    static string ColorDir()
    {
        var buf = stackalloc char[260];
        uint bytes = 520;
        return GetColorDirectoryW(null, buf, ref bytes) ? new string(buf) : Path.Combine(Environment.SystemDirectory, @"spool\drivers\color");
    }

    /// <summary>File name of the HDR profile Windows uses for this screen now.</summary>
    public static string? ActiveProfile(HdrTarget t)
    {
        if (ColorProfileGetDisplayDefault(CurrentUser, t.Adapter, t.SourceId, CptIcc, HdrSubtype, out var p) != 0 || p == 0) return null;
        var s = Marshal.PtrToStringUni(p);
        LocalFree(p);
        return string.IsNullOrEmpty(s) ? null : Path.GetFileName(s);
    }

    public static HdrProfileData? LoadProfile(string? name)
    {
        if (name == null) return null;
        var path = Path.Combine(ColorDir(), Path.GetFileName(name));
        try { return File.Exists(path) ? HdrIcc.Read(File.ReadAllBytes(path)) : null; }
        catch (Exception ex) { Log.Write($"Could not read colour profile {name}: {ex.Message}"); return null; }
    }

    [StructLayout(LayoutKind.Sequential)] struct PROFILE { public uint type; public void* data; public uint size; }
    [DllImport("mscms.dll", SetLastError = true)] static extern nint OpenColorProfileW(PROFILE* p, uint access, uint share, uint creation);
    [DllImport("mscms.dll")] static extern bool IsColorProfileValid(nint h, out bool valid);
    [DllImport("mscms.dll")] static extern bool CloseColorProfile(nint h);

    /// <summary>Asks Windows' own colour system to check a profile, from memory.</summary>
    public static bool IsValid(byte[] file)
    {
        fixed (byte* d = file)
        {
            var p = new PROFILE { type = 2 /*PROFILE_MEMBUFFER*/, data = d, size = (uint)file.Length };
            var h = OpenColorProfileW(&p, 1 /*PROFILE_READ*/, 1, 3);
            if (h == 0) return false;
            try { return IsColorProfileValid(h, out bool ok) && ok; }
            finally { CloseColorProfile(h); }
        }
    }

    public static bool IsOurs(string? name) => name?.StartsWith("ScreenShift HDR ", StringComparison.OrdinalIgnoreCase) == true;

    static string FileName(HdrTarget t, string? current)
    {
        var clean = new string(t.Name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '+').ToArray()).Trim();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(t.DevicePath.ToLowerInvariant())))[..6];
        var name = $"ScreenShift HDR {clean} {id} ";
        // Two names in turn: Windows only reloads a profile when its name changes.
        return name + (current?.EndsWith(" A.icc", StringComparison.OrdinalIgnoreCase) == true ? "B.icc" : "A.icc");
    }

    /// <summary>Brightness limits to use: measured here, else from the profile that was active, else what the monitor reports, else safe guesses.</summary>
    public static (double Min, double Peak, double Full) Limits(HdrTune s, HdrProfileData? basis, HdrTarget t)
    {
        double min = s.MinNits, peak = s.PeakNits, full = s.FullFrameNits;
        if (peak <= 0 && basis is { PeakNits: > 0 and < 10000 }) { peak = basis.PeakNits; min = basis.MinNits; full = basis.FullFrameNits; }
        if (peak <= 0 && Dxgi.OutputLimits(t.Gdi) is { Peak: > 0 } o) { min = o.Min; peak = o.Peak; full = o.Full; }
        if (peak <= 0) peak = 600;
        if (full <= 0 || full > peak) full = Math.Min(peak, s.FullFrameNits > 0 ? s.FullFrameNits : peak);
        return (min, peak, full);
    }

    /// <summary>Builds the profile: our changes first, then whatever the base profile corrects on the screen itself.</summary>
    public static HdrProfileData Build(HdrTune s, HdrProfileData? basis, (double Min, double Peak, double Full) limits, double sdrWhite, bool sdrCurve, double[]? primaries)
    {
        var p = new HdrProfileData
        {
            MinNits = limits.Min, PeakNits = limits.Peak, FullFrameNits = limits.Full,
            ColorTags = basis is { ColorTags.Count: >= 4 } ? basis.ColorTags : HdrIcc.TagsFromPrimaries(primaries ?? [0.680, 0.320, 0.265, 0.690, 0.150, 0.060, 0.3127, 0.3290]),
            Matrix = basis != null ? HdrCurve.Multiply(basis.Matrix, HdrCurve.Matrix(s)) : HdrCurve.Matrix(s),
        };
        var lut = HdrCurve.Lut(s, sdrWhite, limits.Peak, sdrCurve);
        p.Luts = basis?.Luts == null ? [lut, lut, lut] : [.. Enumerable.Range(0, 3).Select(c => lut.Select(v => basis.Map(c, v)).ToArray())];
        return p;
    }

    /// <summary>Installs the tuning on a screen. Returns null on success, else what went wrong. Does nothing if it's already in place.</summary>
    public static string? Apply(HdrTarget t, HdrTune s)
    {
        lock (Gate)
        {
            try
            {
                var active = ActiveProfile(t);
                if (!IsOurs(active)) s.BaseProfile = active;      // first time, or the user picked another profile since: build on that one
                double white = SdrWhite(t);
                if (white <= 0) white = 200;
                bool sdrCurve = !GameRunning || s.GammaInGames;

                var key = $"{s.Gamma},{sdrCurve},{s.Brightness},{s.Contrast},{s.Shadows},{s.Highlights},{s.Saturation},{s.Temperature},{s.Tint},{s.RollOff},{s.PeakNits},{s.FullFrameNits},{s.MinNits},{white:0},{s.BaseProfile}";
                if (IsOurs(active) && active == s.InstalledProfile && Applied.TryGetValue(t.DevicePath, out var have) && have == key) return null;

                var basis = LoadProfile(s.BaseProfile);
                var data = Build(s, basis, Limits(s, basis, t), white, sdrCurve, Edid.Primaries(Edid.Read(t.DevicePath)));
                var err = Install(t, s, data, active);
                if (err == null) { Applied[t.DevicePath] = key; Log.Write($"HDR tuning on {t.Name}: {key}"); }
                return err;
            }
            catch (Exception ex) { Log.Write("HDR tuning failed: " + ex); return ex.Message; }
        }
    }

    /// <summary>For measuring: a profile that changes nothing, so the test pictures show what the screen itself does.</summary>
    public static string? ApplyNeutral(HdrTarget t, HdrTune s)
    {
        lock (Gate)
        {
            try
            {
                var active = ActiveProfile(t);
                if (!IsOurs(active)) s.BaseProfile = active;
                var basis = LoadProfile(s.BaseProfile);
                var data = new HdrProfileData
                {
                    PeakNits = 10000, FullFrameNits = 10000,
                    ColorTags = basis is { ColorTags.Count: >= 4 } ? basis.ColorTags : HdrIcc.TagsFromPrimaries(Edid.Primaries(Edid.Read(t.DevicePath)) ?? [0.680, 0.320, 0.265, 0.690, 0.150, 0.060, 0.3127, 0.3290]),
                };
                Applied.Remove(t.DevicePath);
                return Install(t, s, data, active);
            }
            catch (Exception ex) { Log.Write("HDR measuring profile failed: " + ex); return ex.Message; }
        }
    }

    static string? Install(HdrTarget t, HdrTune s, HdrProfileData data, string? active)
    {
        var old = IsOurs(active) ? active : s.InstalledProfile;
        var name = FileName(t, old);
        var dir = Path.Combine(Path.GetTempPath(), "ScreenShift");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, name);
        File.WriteAllBytes(tmp, HdrIcc.Write(data, $"ScreenShift HDR tuning - {t.Name}"));
        try
        {
            if (File.Exists(Path.Combine(ColorDir(), name))) UninstallColorProfileW(null, name, true);   // a left-over with the same name
            if (!InstallColorProfileW(null, tmp)) return $"Windows didn't accept the colour profile (error {Marshal.GetLastWin32Error()}).";
            int hr = ColorProfileAddDisplayAssociation(CurrentUser, name, t.Adapter, t.SourceId, true, true);
            if (hr != 0) { UninstallColorProfileW(null, name, true); return $"Windows couldn't use the colour profile on this screen (0x{hr:X8})."; }
        }
        finally { try { File.Delete(tmp); } catch { } }
        s.InstalledProfile = name;
        if (old != null && old != name) Discard(t, old);
        return null;
    }

    static void Discard(HdrTarget t, string name)
    {
        if (!IsOurs(name)) return;     // only ever our own files
        ColorProfileRemoveDisplayAssociation(CurrentUser, name, t.Adapter, t.SourceId, true);
        UninstallColorProfileW(null, name, true);
    }

    /// <summary>Takes the tuning off a screen and makes the profile from before active again.</summary>
    public static void Remove(HdrTarget t, HdrTune s)
    {
        lock (Gate)
        {
            var active = ActiveProfile(t);
            Applied.Remove(t.DevicePath);
            if (!IsOurs(active) && s.InstalledProfile == null) return;
            if (IsOurs(active) && s.BaseProfile is { } b)
            {
                int hr = ColorProfileSetDisplayDefaultAssociation(CurrentUser, b, CptIcc, HdrSubtype, t.Adapter, t.SourceId);
                if (hr != 0) Log.Write($"Could not put colour profile {b} back on {t.Name}: 0x{hr:X8}");
            }
            foreach (var n in new[] { active, s.InstalledProfile }.Where(IsOurs).Distinct()) Discard(t, n!);
            s.InstalledProfile = null;
            Log.Write($"HDR tuning off on {t.Name}, profile now {ActiveProfile(t) ?? "none"}");
        }
    }

    /// <summary>Brings every active screen in line with the saved tuning. Cheap when nothing changed. True when a profile was swapped.</summary>
    public static bool ApplyAll(IReadOnlyCollection<HdrTune> tunes)
    {
        if (tunes.All(x => !x.Enabled && x.InstalledProfile == null)) return false;
        bool changed = false;
        foreach (var t in Targets())
        {
            if (tunes.FirstOrDefault(x => x.DevicePath.Equals(t.DevicePath, StringComparison.OrdinalIgnoreCase)) is not { } s) continue;
            var before = s.InstalledProfile;
            if (s.Enabled && t.On) Apply(t, s);
            else if (!s.Enabled && s.InstalledProfile != null) Remove(t, s);   // left over, e.g. the PC went off while measuring
            changed |= before != s.InstalledProfile;
        }
        return changed;
    }
}
