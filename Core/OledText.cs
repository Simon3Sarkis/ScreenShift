using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Native;

namespace ScreenShift.Core;

public enum TextFixMode
{
    /// <summary>Plain grey smoothing: no colour fringes at all.</summary>
    NoFringes,
    /// <summary>ClearType at reduced strength: sharper, with faint fringes.</summary>
    Softer,
}

public enum TextWeight { Normal, Strong, Strongest }

public enum OledPanelPreset
{
    /// <summary>Samsung QD-OLED (triangular RGB): grayscale AA + higher gamma + slightly fuller stems to tame green/magenta vertical fringes.</summary>
    QdOled = 0,
    /// <summary>LG WOLED (RWBG / RGWB): grayscale AA + stronger contrast for crisp horizontal stems.</summary>
    Woled = 1,
    /// <summary>WOLED / mixed panel: low-strength ClearType (35%) for extra sharpness with minimal color fringes.</summary>
    WoledSharp = 2,
    /// <summary>BGR subpixel layout (some OLED TVs and VA/IPS panels): switches ClearType from RGB to BGR.</summary>
    Bgr = 3,
    /// <summary>Custom values chosen in the live OLED text tuner.</summary>
    Custom = 4,
}

public enum LegacyGdiMode
{
    /// <summary>Leave classic Win32 (GDI) apps on ClearType so old dialogs don't look jagged; modern DirectWrite/Chromium/WPF apps still use grayscale per screen.</summary>
    KeepClearType = 0,
    /// <summary>Switch whole-PC GDI smoothing to Standard grayscale when an OLED is the main display (removes fringes in old Win32 apps too, but looks rougher at 100% scale).</summary>
    StandardGrayscale = 1,
}

public sealed class OledTextSettings
{
    public bool Enabled { get; set; }
    public OledPanelPreset Preset { get; set; } = OledPanelPreset.QdOled;
    public TextFixMode Mode { get; set; } = TextFixMode.NoFringes;
    public TextWeight Weight { get; set; } = TextWeight.Normal;

    /// <summary>DirectWrite GammaLevel (1000..2200, representing 1.0..2.2). Controls glyph edge alpha-blending weight.</summary>
    public int GammaLevel { get; set; } = 1900;
    /// <summary>DirectWrite PixelStructure: 0 = Flat (grayscale), 1 = RGB, 2 = BGR.</summary>
    public int PixelStructure { get; set; }
    /// <summary>DirectWrite ClearTypeLevel (0..100).</summary>
    public int ClearTypeLevel { get; set; }
    /// <summary>DirectWrite GrayscaleEnhancedContrastLevel (0..300).</summary>
    public int GrayscaleContrast { get; set; } = 180;
    /// <summary>DirectWrite EnhancedContrastLevel (0..300).</summary>
    public int EnhancedContrast { get; set; } = 100;
    /// <summary>How to handle legacy Win32/GDI apps (whole-PC setting).</summary>
    public LegacyGdiMode LegacyGdi { get; set; } = LegacyGdiMode.KeepClearType;

    /// <summary>Screens that need it, by device path. Empty = every screen.</summary>
    public List<string> Screens { get; set; } = [];

    // What was there before, to put back (null = not changed by ScreenShift)
    public int? SmoothingBefore { get; set; }
    public int? ContrastBefore { get; set; }
    public int? OrientationBefore { get; set; }
    /// <summary>"DISPLAY1" -> the values in its text settings before (a null value = it wasn't set).</summary>
    public Dictionary<string, Dictionary<string, int?>> DisplaysBefore { get; set; } = [];

    public void ApplyPreset(OledPanelPreset preset)
    {
        Preset = preset;
        switch (preset)
        {
            case OledPanelPreset.QdOled:
                Mode = TextFixMode.NoFringes; PixelStructure = 0; ClearTypeLevel = 0; GammaLevel = 1900; GrayscaleContrast = 180; EnhancedContrast = 100; Weight = TextWeight.Strong;
                break;
            case OledPanelPreset.Woled:
                Mode = TextFixMode.NoFringes; PixelStructure = 0; ClearTypeLevel = 0; GammaLevel = 1600; GrayscaleContrast = 220; EnhancedContrast = 100; Weight = TextWeight.Strong;
                break;
            case OledPanelPreset.WoledSharp:
                Mode = TextFixMode.Softer; PixelStructure = 1; ClearTypeLevel = 35; GammaLevel = 1800; GrayscaleContrast = 150; EnhancedContrast = 100; Weight = TextWeight.Normal;
                break;
            case OledPanelPreset.Bgr:
                Mode = TextFixMode.Softer; PixelStructure = 2; ClearTypeLevel = 100; GammaLevel = 1800; GrayscaleContrast = 100; EnhancedContrast = 50; Weight = TextWeight.Normal;
                break;
        }
    }
}

/// <summary>
/// Fixes coloured edges around text on OLED screens. ClearType assumes every pixel is a red, green and blue stripe side by side;
/// OLED panels arrange them differently (triangle on QD-OLED, an extra white one on WOLED), so its colour trick shows up as fringes.
/// Tunes per-display DirectWrite parameters (PixelStructure, ClearTypeLevel, GammaLevel, GrayscaleEnhancedContrastLevel, EnhancedContrastLevel)
/// and optionally whole-PC legacy GDI smoothing + orientation.
/// </summary>
public static class OledText
{
    const string PerDisplay = @"Software\Microsoft\Avalon.Graphics";
    const uint GetSmoothing = 0x200A, SetSmoothing = 0x200B;
    const uint GetContrast = 0x200C, SetContrast = 0x200D;
    const uint GetOrientation = 0x2012, SetOrientation = 0x2013;
    const int Grey = 1, ClearType = 2;
    const int OrientBgr = 0, OrientRgb = 1;
    static readonly string[] Values = ["PixelStructure", "ClearTypeLevel", "GammaLevel", "TextContrastLevel", "EnhancedContrastLevel", "GrayscaleEnhancedContrastLevel"];

    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, nint value, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);

    static readonly object Gate = new();

    /// <summary>1 = grey smoothing, 2 = ClearType (the setting for the whole PC).</summary>
    public static int SmoothingType
    {
        get => SystemParametersInfoW(GetSmoothing, 0, out int v, 0) ? v : ClearType;
        private set { if (!SystemParametersInfoW(SetSmoothing, 0, (nint)value, 0x3 /*save and tell running apps*/)) Log.Write($"Font smoothing change failed: {Marshal.GetLastWin32Error()}"); }
    }

    /// <summary>GDI ClearType gamma contrast (1000..2200, whole PC).</summary>
    public static int SmoothingContrast
    {
        get => SystemParametersInfoW(GetContrast, 0, out int v, 0) ? v : 1200;
        private set { if (!SystemParametersInfoW(SetContrast, 0, (nint)value, 0x3)) Log.Write($"Font contrast change failed: {Marshal.GetLastWin32Error()}"); }
    }

    /// <summary>0 = BGR, 1 = RGB (whole PC GDI orientation).</summary>
    public static int SmoothingOrientation
    {
        get => SystemParametersInfoW(GetOrientation, 0, out int v, 0) ? v : OrientRgb;
        private set { if (!SystemParametersInfoW(SetOrientation, 0, (nint)value, 0x3)) Log.Write($"Font orientation change failed: {Marshal.GetLastWin32Error()}"); }
    }

    /// <summary>What to store in Avalon.Graphics for one screen.</summary>
    public static Dictionary<string, int> ValuesFor(OledTextSettings s)
    {
        int pixelStruct = Math.Clamp(s.PixelStructure, 0, 2);
        int ctLevel = pixelStruct == 0 ? 0 : Math.Clamp(s.ClearTypeLevel, 0, 100);
        int gamma = Math.Clamp(s.GammaLevel > 0 ? s.GammaLevel : 1800, 1000, 2200);
        int grayContrast = Math.Clamp(s.GrayscaleContrast, 0, 300);
        int enhContrast = Math.Clamp(s.EnhancedContrast, 0, 300);
        int textContrast = grayContrast >= 240 ? 5 : grayContrast >= 140 ? 3 : 1;

        return new Dictionary<string, int>
        {
            ["PixelStructure"] = pixelStruct,
            ["ClearTypeLevel"] = ctLevel,
            ["GammaLevel"] = gamma,
            ["TextContrastLevel"] = textContrast,
            ["EnhancedContrastLevel"] = enhContrast,
            ["GrayscaleEnhancedContrastLevel"] = grayContrast,
        };
    }

    /// <summary>Makes Windows match the settings for the screens that are on now. Returns true when something changed (apps need a restart to pick it up).</summary>
    public static bool Update(OledTextSettings s)
    {
        lock (Gate)
        {
            bool changed = false;
            try
            {
                bool Wanted(string dev) => s.Enabled && (s.Screens.Count == 0 || s.Screens.Contains(dev, StringComparer.OrdinalIgnoreCase));
                var ids = Monitors.Identify();
                var want = ids.Where(i => Wanted(i.Value.DevicePath)).Select(i => i.Key.Replace(@"\\.\", "")).ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Modern apps (DirectWrite / WPF / Chromium / Electron): per screen
                foreach (var name in s.DisplaysBefore.Keys.Where(k => !want.Contains(k)).ToList())
                {
                    using var k = Registry.CurrentUser.CreateSubKey($@"{PerDisplay}\{name}");
                    foreach (var (v, old) in s.DisplaysBefore[name])
                        if (old is int o) k.SetValue(v, o, RegistryValueKind.DWord); else k.DeleteValue(v, false);
                    s.DisplaysBefore.Remove(name);
                    changed = true;
                }
                var values = ValuesFor(s);
                foreach (var name in want)
                {
                    using var k = Registry.CurrentUser.CreateSubKey($@"{PerDisplay}\{name}");
                    if (!s.DisplaysBefore.TryGetValue(name, out var before))
                        s.DisplaysBefore[name] = before = Values.ToDictionary(v => v, v => k.GetValue(v) as int?);
                    foreach (var v in Values)
                    {
                        int? target = values.TryGetValue(v, out int t) ? t : before.GetValueOrDefault(v);
                        if (k.GetValue(v) as int? == target) continue;
                        if (target is int x) k.SetValue(v, x, RegistryValueKind.DWord); else k.DeleteValue(v, false);
                        changed = true;
                    }
                }

                // Older GDI apps: one setting for the PC, follows the main display
                var main = Monitors.Enumerate().FirstOrDefault(m => m.Primary)?.GdiName.Replace(@"\\.\", "");
                bool onMain = main != null && want.Contains(main);
                bool wantGreyGdi = onMain && s.PixelStructure == 0 && s.LegacyGdi == LegacyGdiMode.StandardGrayscale;
                if (wantGreyGdi)
                {
                    s.SmoothingBefore ??= SmoothingType;
                    if (SmoothingType != Grey) { SmoothingType = Grey; changed = true; }
                }
                else if (s.SmoothingBefore is int oldSm)
                {
                    if (SmoothingType != oldSm) { SmoothingType = oldSm; changed = true; }
                    s.SmoothingBefore = null;
                }

                // GDI ClearType orientation (BGR vs RGB) and contrast when main display uses RGB/BGR tuning
                if (onMain && s.PixelStructure is 1 or 2)
                {
                    int wantOrient = s.PixelStructure == 2 ? OrientBgr : OrientRgb;
                    s.OrientationBefore ??= SmoothingOrientation;
                    if (SmoothingOrientation != wantOrient) { SmoothingOrientation = wantOrient; changed = true; }

                    int wantContrast = Math.Clamp(s.GammaLevel > 0 ? s.GammaLevel : 1800, 1000, 2200);
                    s.ContrastBefore ??= SmoothingContrast;
                    if (SmoothingContrast != wantContrast) { SmoothingContrast = wantContrast; changed = true; }
                }
                else
                {
                    if (s.OrientationBefore is int oldOr)
                    {
                        if (SmoothingOrientation != oldOr) { SmoothingOrientation = oldOr; changed = true; }
                        s.OrientationBefore = null;
                    }
                    if (s.ContrastBefore is int oldCt)
                    {
                        if (SmoothingContrast != oldCt) { SmoothingContrast = oldCt; changed = true; }
                        s.ContrastBefore = null;
                    }
                }

                if (changed) Log.Write($"OLED text fix {(s.Enabled ? $"{s.Preset} (geom={s.PixelStructure}, ct={s.ClearTypeLevel}, gamma={s.GammaLevel}, grayC={s.GrayscaleContrast}, gdi={s.LegacyGdi}) on {string.Join(", ", want)}" : "off")}, GDI smoothing={SmoothingType}");
            }
            catch (Exception ex) { Log.Write("OLED text fix failed: " + ex.Message); }
            return changed;
        }
    }

    // ------------------------------------------------------------ diagnostics & app helpers

    /// <summary>Live DirectWrite parameters resolved by Windows for every active screen.</summary>
    public static List<(string Gdi, string Name, string DevicePath, double Scale, DWriteParams? Params)> LiveStatus()
    {
        var ids = Monitors.Identify();
        var list = new List<(string, string, string, double, DWriteParams?)>();
        foreach (var m in Monitors.Enumerate())
        {
            var id = ids.TryGetValue(m.GdiName, out var x) ? x : (m.GdiName, m.Name);
            list.Add((m.GdiName, id.Item2, id.Item1, m.Scale, DirectWrite.ReadMonitorParams(m.Handle)));
        }
        return list;
    }

    /// <summary>True if MacType is running or installed (can conflict with DirectWrite tuning).</summary>
    public static bool IsMacTypeActive()
    {
        try
        {
            var exes = GameWatcher.RunningExes();
            return exes.Contains("MacTray.exe") || exes.Contains("MacLoader.exe") || exes.Contains("MacLoader64.exe");
        }
        catch { return false; }
    }

    /// <summary>Contextual tips for physical OLED fringing (100% scaling, very bright HDR desktop).</summary>
    public static List<string> Tips(OledTextSettings s)
    {
        var tips = new List<string>();
        if (IsMacTypeActive())
            tips.Add("MacType is running — disable one of the two so they don't fight over font rendering.");

        var status = LiveStatus();
        foreach (var st in status)
        {
            bool selected = s.Screens.Count == 0 || s.Screens.Contains(st.DevicePath, StringComparer.OrdinalIgnoreCase);
            if (!selected) continue;
            if (st.Scale <= 1.05)
                tips.Add($"{st.Name} is at 100% scaling — raising scaling to 125%–150% in Arrange displays significantly reduces physical OLED subpixel fringing.");
        }
        foreach (var t in HdrTuner.Targets().Where(x => x.On))
        {
            bool selected = s.Screens.Count == 0 || s.Screens.Contains(t.DevicePath, StringComparer.OrdinalIgnoreCase);
            if (!selected) continue;
            double sw = HdrTuner.SdrWhite(t);
            if (sw >= 280)
                tips.Add($"{t.Name} has SDR white at {sw:0} nits in HDR mode — lowering it to 120–200 nits in HDR tuning noticeably reduces green/magenta edge bloom on OLED text.");
        }
        return tips;
    }

    // ---- Firefox reversible user.js integration
    const string FfStart = "// --- ScreenShift OLED text start ---";
    const string FfEnd = "// --- ScreenShift OLED text end ---";

    public static List<string> FirefoxProfiles()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetDirectories(dir).Where(d => File.Exists(Path.Combine(d, "prefs.js"))).ToList();
    }

    public static bool IsFirefoxPatched() =>
        FirefoxProfiles().Any(d => { var f = Path.Combine(d, "user.js"); return File.Exists(f) && File.ReadAllText(f).Contains(FfStart); });

    /// <summary>Reversibly writes or removes ScreenShift's DirectWrite/ClearType prefs in Firefox user.js files.</summary>
    public static int SetFirefoxTuning(OledTextSettings s, bool enable)
    {
        int count = 0;
        var vals = ValuesFor(s);
        string block = $"""
            {FfStart}
            user_pref("gfx.font_rendering.cleartype_params.pixel_structure", {vals["PixelStructure"]});
            user_pref("gfx.font_rendering.cleartype_params.cleartype_level", {vals["ClearTypeLevel"]});
            user_pref("gfx.font_rendering.cleartype_params.gamma", {vals["GammaLevel"]});
            user_pref("gfx.font_rendering.cleartype_params.enhanced_contrast", {(vals["PixelStructure"] == 0 ? vals["GrayscaleEnhancedContrastLevel"] : vals["EnhancedContrastLevel"])});
            user_pref("gfx.font_rendering.cleartype_params.rendering_mode", 5);
            {FfEnd}
            """;

        foreach (var dir in FirefoxProfiles())
        {
            var path = Path.Combine(dir, "user.js");
            string text = File.Exists(path) ? File.ReadAllText(path) : "";
            int a = text.IndexOf(FfStart, StringComparison.Ordinal);
            int b = a >= 0 ? text.IndexOf(FfEnd, a, StringComparison.Ordinal) : -1;
            if (a >= 0 && b >= a)
                text = (text[..a] + text[(b + FfEnd.Length)..]).TrimEnd();

            if (enable)
                text = (text.Length > 0 ? text + Environment.NewLine + Environment.NewLine : "") + block + Environment.NewLine;

            if (!enable && string.IsNullOrWhiteSpace(text))
            {
                if (File.Exists(path)) File.Delete(path);
            }
            else File.WriteAllText(path, text);
            count++;
        }
        Log.Write($"Firefox OLED text {(enable ? "applied" : "removed")} across {count} profile(s)");
        return count;
    }

    /// <summary>Restarts explorer.exe cleanly so the taskbar, Start menu and file explorer pick up new DirectWrite settings without signing out.</summary>
    public static void RestartExplorer()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } finally { p.Dispose(); } }
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
            Log.Write("Restarted explorer.exe for OLED text update");
        }
        catch (Exception ex) { Log.Write("Explorer restart failed: " + ex.Message); }
    }
}
