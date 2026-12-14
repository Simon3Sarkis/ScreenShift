using ScreenShift.Core;
using ScreenShift.UI;

namespace ScreenShift;

/// <summary>An on/off setting shown in the tray menu and as a tile in the tray flyout.</summary>
/// <param name="Short">Label on the small tiles of the tray flyout.</param>
public sealed record QuickToggle(string Name, string Glyph, Func<bool> Get, Action<bool> Set, string? Hint = null, string? Short = null);

public partial class App
{
    /// <summary>The on/off settings offered in the tray, in display order. Read fresh each time.</summary>
    public List<QuickToggle> QuickToggles()
    {
        var list = new List<QuickToggle>
        {
            new("HDR", Osd.Hdr, () => Hdr.AnyOn, SetHdrNow, Settings.HdrHotkey?.ToString()),
            new("Game HDR", Osd.Game, () => Settings.GameHdr, SetGameHdr, Settings.GameHdrHotkey?.ToString()),
            new("Cursor alignment", Osd.Mouse, () => Settings.CursorBridge, SetBridge, Settings.BridgeToggleHotkey?.ToString(), "Cursor align"),
            new("Black out when idle", Osd.Moon, () => Settings.IdleBlackout, SetIdleBlackout, Settings.IdleBlackoutToggleHotkey?.ToString(), "Idle black-out"),
            new("Blank screensaver", Osd.Screensaver, () => Screensaver.IsBlankOn, SetScreensaver, Short: "Screensaver"),
            new("HDR tuning", "\uE9E9", () => HdrTuningOn, SetHdrTuning, Settings.HdrTuningHotkey?.ToString()),
            new("OLED text fix", "\uE8D2", () => Settings.OledText.Enabled, SetOledText, Short: "OLED text"),
            new("Hide taskbar", Osd.Taskbar, () => SafeGet(() => Taskbar.AutoHide), SetTaskbarAutoHide, Settings.TaskbarToggleHotkey?.ToString()),
        };
        return list;
    }

    static bool SafeGet(Func<bool> f) { try { return f(); } catch { return false; } }

    /// <summary>Contents of the right-click tray menu.</summary>
    public List<MenuEntry> BuildTrayMenu()
    {
        var m = new List<MenuEntry>();
        m.Add(new MenuHeader("Display profiles"));
        if (Settings.Profiles.Count == 0)
            m.Add(new MenuItemEntry("\uE74E", "Save your current layout…", ShowMain));
        foreach (var p in Settings.Profiles)
        {
            bool active = p.Id == Settings.LastProfileId;
            m.Add(new MenuItemEntry(active ? "\uE73E" : "\uE7F4", p.Name, () => _ = ApplyProfile(p), p.Hotkey?.ToString(), Bold: active));
        }
        m.Add(new MenuItemEntry("\uE70F", "Arrange displays…", () => ShowPage(ScreenShift.MainWindow.NavLayout)));

        m.Add(new MenuSeparator());
        m.Add(new MenuHeader("Quick settings"));
        foreach (var t in QuickToggles())
        {
            var on = t.Get();
            m.Add(new MenuItemEntry(t.Glyph, t.Name, () => t.Set(!on), t.Hint, Checked: on, KeepOpen: true));
        }

        m.Add(new MenuSeparator());
        m.Add(new MenuItemEntry(Osd.Moon, "Black out now", Engine.ToggleBlackout, Settings.BlackoutHotkey?.ToString()));
        m.Add(new MenuItemEntry("\uE7E8", "Turn screens off (sleep)", ScreenPower.SleepDisplays));
        m.Add(new MenuItemEntry("\uE7BA", "All displays on (emergency)", Emergency, Settings.EmergencyHotkey?.ToString()));

        m.Add(new MenuSeparator());
        m.Add(new MenuItemEntry("\uE8A7", "Open ScreenShift", ShowMain, Bold: false));
        if (AvailableUpdate is { } u) m.Add(new MenuItemEntry("\uE896", $"Install update {u.Version}", ShowSettingsPage));
        m.Add(new MenuItemEntry("\uE711", "Exit", ExitApp));
        return m;
    }

    // ------------------------------------------------------------ HDR

    public void SetHdrNow(bool on)
    {
        if (!Hdr.AnySupported) { UI.Osd.Show("None of the screens that are on support HDR", UI.Osd.Error); return; }
        var changed = Hdr.Set(on);
        UI.Osd.Show(on ? "HDR on" : "HDR off", UI.Osd.Hdr);
        if (changed.Count > 0) Log.Write($"HDR {(on ? "on" : "off")} by hand: {string.Join(", ", changed.Select(c => c.Name))}");
        HdrChanged?.Invoke();
    }

    public event Action? HdrChanged;
    public void RaiseHdrChanged() => HdrChanged?.Invoke();
}
