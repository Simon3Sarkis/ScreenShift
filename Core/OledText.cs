using System.Runtime.InteropServices;
using Microsoft.Win32;
using ScreenShift.Native;

namespace ScreenShift.Core;

public enum TextFixMode
{
    /// <summary>Plain grey smoothing: no colour fringes at all.</summary>
    NoFringes,
    /// <summary>ClearType at half strength: sharper, with faint fringes.</summary>
    Softer,
}

public enum TextWeight { Normal, Strong, Strongest }

public sealed class OledTextSettings
{
    public bool Enabled { get; set; }
    public TextFixMode Mode { get; set; } = TextFixMode.NoFringes;
    public TextWeight Weight { get; set; } = TextWeight.Normal;
    /// <summary>Screens that need it, by device path. Empty = every screen.</summary>
    public List<string> Screens { get; set; } = [];

    // What was there before, to put back (null = not changed by ScreenShift)
    public int? SmoothingBefore { get; set; }
    /// <summary>"DISPLAY1" -> the values in its text settings before (a null value = it wasn't set).</summary>
    public Dictionary<string, Dictionary<string, int?>> DisplaysBefore { get; set; } = [];
}

/// <summary>
/// Fixes coloured edges around text on OLED screens. ClearType assumes every pixel is a red, green and blue stripe side by side;
/// OLED panels arrange them differently (triangle on QD-OLED, an extra white one on WOLED), so its colour trick shows up as fringes.
/// Newer apps read the setting per screen, older ones only have one setting for the whole PC: that one follows the main display.
/// </summary>
public static class OledText
{
    const string PerDisplay = @"Software\Microsoft\Avalon.Graphics";
    const uint GetSmoothing = 0x200A, SetSmoothing = 0x200B;
    const int Grey = 1, ClearType = 2;
    static readonly string[] Values = ["PixelStructure", "ClearTypeLevel", "TextContrastLevel", "EnhancedContrastLevel", "GrayscaleEnhancedContrastLevel"];

    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, nint value, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);

    static readonly object Gate = new();

    /// <summary>1 = grey smoothing, 2 = ClearType (the setting for the whole PC).</summary>
    public static int SmoothingType
    {
        get => SystemParametersInfoW(GetSmoothing, 0, out int v, 0) ? v : ClearType;
        private set { if (!SystemParametersInfoW(SetSmoothing, 0, (nint)value, 0x3 /*save and tell running apps*/)) Log.Write($"Font smoothing change failed: {Marshal.GetLastWin32Error()}"); }
    }

    /// <summary>What to store for one screen.</summary>
    public static Dictionary<string, int> ValuesFor(OledTextSettings s)
    {
        var d = new Dictionary<string, int>
        {
            ["PixelStructure"] = s.Mode == TextFixMode.NoFringes ? 0 : 1,
            ["ClearTypeLevel"] = s.Mode == TextFixMode.NoFringes ? 0 : 50,
        };
        if (s.Weight != TextWeight.Normal)
        {
            bool most = s.Weight == TextWeight.Strongest;
            d["TextContrastLevel"] = most ? 5 : 3;
            d["EnhancedContrastLevel"] = most ? 200 : 100;
            d["GrayscaleEnhancedContrastLevel"] = most ? 300 : 200;
        }
        return d;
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

                // Newer apps: per screen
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

                // Older apps: one setting for the PC, follows the main display
                var main = Monitors.Enumerate().FirstOrDefault(m => m.Primary)?.GdiName.Replace(@"\\.\", "");
                bool grey = s.Mode == TextFixMode.NoFringes && main != null && want.Contains(main);
                if (grey)
                {
                    s.SmoothingBefore ??= SmoothingType;
                    if (SmoothingType != Grey) { SmoothingType = Grey; changed = true; }
                }
                else if (s.SmoothingBefore is int old)
                {
                    if (SmoothingType != old) { SmoothingType = old; changed = true; }
                    s.SmoothingBefore = null;
                }
                if (changed) Log.Write($"OLED text fix {(s.Enabled ? $"{s.Mode}/{s.Weight} on {string.Join(", ", want)}" : "off")}, whole-PC smoothing type {SmoothingType}");
            }
            catch (Exception ex) { Log.Write("OLED text fix failed: " + ex.Message); }
            return changed;
        }
    }
}
