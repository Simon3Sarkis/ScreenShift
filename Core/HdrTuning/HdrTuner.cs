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
/// Also supports SDR-mode wide-gamut sRGB clamping via an SDR MHC2 profile.
/// </summary>
public static unsafe class HdrTuner
{
    const int CurrentUser = 1, CptIcc = 0, SdrSubtype = 7 /*CPST_STANDARD_DISPLAY_COLOR_MODE*/, HdrSubtype = 8 /*CPST_EXTENDED_DISPLAY_COLOR_MODE*/;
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
    static readonly Dictionary<string, string> Applied = new(StringComparer.OrdinalIgnoreCase);     // device path -> installed HDR profile key
    static readonly Dictionary<string, string> AppliedSdr = new(StringComparer.OrdinalIgnoreCase);  // device path -> installed SDR clamp key

    /// <summary>True while a game from the list runs (the SDR curve is then left out unless it's wanted in games too).</summary>
    public static bool GameRunning { get; set; }
    /// <summary>True while a fullscreen video player runs (pauses the SDR desktop gamma curve so HDR videos aren't darkened).</summary>
    public static bool VideoRunning { get; set; }
    /// <summary>Manual quick pause for the desktop SDR gamma curve (e.g. from the tray before watching an HDR movie).</summary>
    public static bool PauseSdrCurve { get; set; }
    /// <summary>Optional per-game HDR look preset active while a listed game runs (null = use the screen's normal tuning).</summary>
    public static HdrLookPreset? ActiveGamePreset { get; set; }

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

    /// <summary>File name of the HDR (or SDR when <paramref name="hdr"/> is false) profile Windows uses for this screen now.</summary>
    public static string? ActiveProfile(HdrTarget t, bool hdr = true)
    {
        if (ColorProfileGetDisplayDefault(CurrentUser, t.Adapter, t.SourceId, CptIcc, hdr ? HdrSubtype : SdrSubtype, out var p) != 0 || p == 0) return null;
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
    public static bool IsOurSdr(string? name) => name?.StartsWith("ScreenShift SDR ", StringComparison.OrdinalIgnoreCase) == true;

    static string FileName(HdrTarget t, string? current, bool hdr = true)
    {
        var clean = new string(t.Name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '+').ToArray()).Trim();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(t.DevicePath.ToLowerInvariant())))[..6];
        var prefix = hdr ? "ScreenShift HDR " : "ScreenShift SDR ";
        var name = $"{prefix}{clean} {id} ";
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
            MatrixOffset = basis != null ? [.. basis.MatrixOffset] : [0, 0, 0],
        };
        var lut = HdrCurve.Lut(s, sdrWhite, limits.Peak, sdrCurve, minNits: limits.Min);
        p.Luts = basis?.Luts == null ? [lut, lut, lut] : [.. Enumerable.Range(0, 3).Select(c => lut.Select(v => basis.Map(c, v)).ToArray())];
        return p;
    }

    /// <summary>Builds an SDR MHC2 profile that clamps a wide-gamut panel's native primaries to sRGB.</summary>
    public static HdrProfileData BuildSdrClamp(double[] primaries) => new()
    {
        MinNits = 0, PeakNits = 100, FullFrameNits = 100,
        ColorTags = HdrIcc.TagsFromPrimaries(primaries),
        Matrix = HdrIcc.SrgbClampMatrix(primaries),
    };

    /// <summary>Whether the SDR desktop gamma curve should currently be active for <paramref name="s"/>.</summary>
    public static bool ShouldApplySdrCurve(HdrTune s) =>
        !PauseSdrCurve
        && (!GameRunning || s.GammaInGames)
        && (!VideoRunning || !s.PauseInVideo);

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

                var effective = ActiveGamePreset != null ? s.WithPreset(ActiveGamePreset) : s;
                bool sdrCurve = ShouldApplySdrCurve(effective);

                var key = $"{effective.Gamma},{sdrCurve},{effective.BlackFloor},{effective.Brightness},{effective.Contrast},{effective.Shadows},{effective.Highlights},{effective.Saturation},{effective.Temperature},{effective.Tint},{effective.RedGain},{effective.GreenGain},{effective.BlueGain},{effective.RollOff},{effective.SoftClipPeak},{s.PeakNits},{s.FullFrameNits},{s.MinNits},{white:0},{s.BaseProfile}";
                if (IsOurs(active) && active == s.InstalledProfile && Applied.TryGetValue(t.DevicePath, out var have) && have == key) return null;

                var basis = LoadProfile(s.BaseProfile);
                var data = Build(effective, basis, Limits(s, basis, t), white, sdrCurve, Edid.Primaries(Edid.Read(t.DevicePath)));
                var err = Install(t, s, data, active, hdr: true);
                if (err == null) { Applied[t.DevicePath] = key; Log.Write($"HDR tuning on {t.Name}: {key}"); }
                return err;
            }
            catch (Exception ex) { Log.Write("HDR tuning failed: " + ex); return ex.Message; }
        }
    }

    /// <summary>For measuring or live before/after comparison: installs a profile that changes nothing.</summary>
    public static string? ApplyNeutral(HdrTarget t, HdrTune s, bool forMeasuring = true)
    {
        lock (Gate)
        {
            try
            {
                var active = ActiveProfile(t);
                if (!IsOurs(active)) s.BaseProfile = active;
                var basis = LoadProfile(s.BaseProfile);
                var limits = forMeasuring ? (0.0, 10000.0, 10000.0) : Limits(s, basis, t);
                var data = new HdrProfileData
                {
                    MinNits = limits.Item1, PeakNits = limits.Item2, FullFrameNits = limits.Item3,
                    ColorTags = basis is { ColorTags.Count: >= 4 } ? basis.ColorTags : HdrIcc.TagsFromPrimaries(Edid.Primaries(Edid.Read(t.DevicePath)) ?? [0.680, 0.320, 0.265, 0.690, 0.150, 0.060, 0.3127, 0.3290]),
                    Matrix = forMeasuring || basis == null ? [1, 0, 0, 0, 1, 0, 0, 0, 1] : [.. basis.Matrix],
                    MatrixOffset = forMeasuring || basis == null ? [0, 0, 0] : [.. basis.MatrixOffset],
                    Luts = forMeasuring ? null : basis?.Luts,
                };
                Applied.Remove(t.DevicePath);
                return Install(t, s, data, active, hdr: true);
            }
            catch (Exception ex) { Log.Write("HDR neutral profile failed: " + ex); return ex.Message; }
        }
    }

    /// <summary>Installs an SDR MHC2 sRGB clamp profile on a wide-gamut screen.</summary>
    public static string? ApplySdrClamp(HdrTarget t, HdrTune s)
    {
        lock (Gate)
        {
            try
            {
                var primaries = Edid.Primaries(Edid.Read(t.DevicePath));
                if (primaries == null) return "Could not read this screen's colour primaries from EDID.";
                var active = ActiveProfile(t, hdr: false);
                if (!IsOurSdr(active)) s.SdrClampBaseProfile = active;

                var key = string.Join(",", primaries.Select(v => v.ToString("0.0000"))) + "|" + s.SdrClampBaseProfile;
                if (IsOurSdr(active) && active == s.SdrClampInstalledProfile && AppliedSdr.TryGetValue(t.DevicePath, out var have) && have == key) return null;

                var data = BuildSdrClamp(primaries);
                var err = Install(t, s, data, active, hdr: false);
                if (err == null) { AppliedSdr[t.DevicePath] = key; Log.Write($"SDR sRGB clamp on {t.Name} (gamut {HdrIcc.GamutAreaRatio(primaries) * 100:0}% sRGB)"); }
                return err;
            }
            catch (Exception ex) { Log.Write("SDR sRGB clamp failed: " + ex); return ex.Message; }
        }
    }

    public static void RemoveSdrClamp(HdrTarget t, HdrTune s)
    {
        lock (Gate)
        {
            var active = ActiveProfile(t, hdr: false);
            AppliedSdr.Remove(t.DevicePath);
            if (!IsOurSdr(active) && s.SdrClampInstalledProfile == null) return;
            if (IsOurSdr(active) && s.SdrClampBaseProfile is { } b)
            {
                int hr = ColorProfileSetDisplayDefaultAssociation(CurrentUser, b, CptIcc, SdrSubtype, t.Adapter, t.SourceId);
                if (hr != 0) Log.Write($"Could not put SDR profile {b} back on {t.Name}: 0x{hr:X8}");
            }
            foreach (var n in new[] { active, s.SdrClampInstalledProfile }.Where(IsOurSdr).Distinct()) Discard(t, n!, hdr: false);
            s.SdrClampInstalledProfile = null;
            Log.Write($"SDR sRGB clamp off on {t.Name}, profile now {ActiveProfile(t, hdr: false) ?? "none"}");
        }
    }

    static string? Install(HdrTarget t, HdrTune s, HdrProfileData data, string? active, bool hdr)
    {
        bool ours = hdr ? IsOurs(active) : IsOurSdr(active);
        var prevInstalled = hdr ? s.InstalledProfile : s.SdrClampInstalledProfile;
        var old = ours ? active : prevInstalled;
        var name = FileName(t, old, hdr);
        var dir = Path.Combine(Path.GetTempPath(), "ScreenShift");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, name);
        File.WriteAllBytes(tmp, HdrIcc.Write(data, hdr ? $"ScreenShift HDR tuning - {t.Name}" : $"ScreenShift SDR sRGB clamp - {t.Name}"));
        try
        {
            if (File.Exists(Path.Combine(ColorDir(), name))) UninstallColorProfileW(null, name, true);   // a left-over with the same name
            if (!InstallColorProfileW(null, tmp)) return $"Windows didn't accept the colour profile (error {Marshal.GetLastWin32Error()}).";
            int hr = ColorProfileAddDisplayAssociation(CurrentUser, name, t.Adapter, t.SourceId, true, hdr);
            if (hr != 0) { UninstallColorProfileW(null, name, true); return $"Windows couldn't use the colour profile on this screen (0x{hr:X8})."; }
        }
        finally { try { File.Delete(tmp); } catch { } }
        if (hdr) s.InstalledProfile = name;
        else s.SdrClampInstalledProfile = name;
        if (old != null && old != name) Discard(t, old, hdr);
        return null;
    }

    static void Discard(HdrTarget t, string name, bool hdr = true)
    {
        if (hdr ? !IsOurs(name) : !IsOurSdr(name)) return;     // only ever our own files
        ColorProfileRemoveDisplayAssociation(CurrentUser, name, t.Adapter, t.SourceId, hdr);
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
            foreach (var n in new[] { active, s.InstalledProfile }.Where(IsOurs).Distinct()) Discard(t, n!, hdr: true);
            s.InstalledProfile = null;
            Log.Write($"HDR tuning off on {t.Name}, profile now {ActiveProfile(t) ?? "none"}");
        }
    }

    /// <summary>Brings every active screen in line with the saved tuning (HDR + SDR clamp). Cheap when nothing changed. True when a profile was swapped.</summary>
    public static bool ApplyAll(IReadOnlyCollection<HdrTune> tunes)
    {
        if (tunes.All(x => !x.Enabled && x.InstalledProfile == null && !x.SdrClamp && x.SdrClampInstalledProfile == null)) return false;
        bool changed = false;
        foreach (var t in Targets())
        {
            if (tunes.FirstOrDefault(x => x.DevicePath.Equals(t.DevicePath, StringComparison.OrdinalIgnoreCase)) is not { } s) continue;
            var before = s.InstalledProfile;
            var beforeSdr = s.SdrClampInstalledProfile;
            if (s.Enabled && t.On) Apply(t, s);
            else if (!s.Enabled && s.InstalledProfile != null) Remove(t, s);   // left over, e.g. the PC went off while measuring

            if (s.SdrClamp) ApplySdrClamp(t, s);
            else if (s.SdrClampInstalledProfile != null) RemoveSdrClamp(t, s);

            changed |= before != s.InstalledProfile || beforeSdr != s.SdrClampInstalledProfile;
        }
        return changed;
    }
}
