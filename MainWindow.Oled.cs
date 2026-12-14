using System.Windows;
using System.Windows.Controls;
using ScreenShift.Core;
using ScreenShift.UI;

namespace ScreenShift;

/// <summary>OLED care page: screensaver and real screen-off settings (added below the black-out cards).</summary>
public partial class MainWindow
{
    CheckBox? _ssToggle, _ssLock, _sleepMode, _allTaskbars;
    ComboBox? _ssMinutes, _offAfter;
    TextBlock? _ssDesc;
    bool _oledExtrasLoading;

    static readonly int[] SaverMinutes = [1, 2, 3, 5, 10, 15, 20, 30, 45, 60];
    static readonly int[] OffMinutes = [0, 1, 2, 3, 5, 10, 15, 20, 30, 45, 60, 120];

    static string Min(int m) => m == 0 ? "Never" : m < 60 ? $"{m} min" : m == 60 ? "1 hour" : $"{m / 60} hours";

    void BuildOledExtras()
    {
        OledExtras.Children.Add(Cards.Header("Screensaver"));
        _ssMinutes = Cards.Combo(SaverMinutes.Select(m => (Min(m), m)), 10, m =>
        {
            if (_oledExtrasLoading) return;
            Screensaver.TimeoutMinutes = m;
            if (Screensaver.IsBlankOn) Osd.Show($"Blank screensaver after {m} min", Osd.Screensaver);
        }, 110);
        _ssMinutes.Margin = new Thickness(0, 0, 16, 0);
        _ssToggle = Cards.Toggle(false, on => { if (!_oledExtrasLoading) App.Current2.SetScreensaver(on); });
        OledExtras.Children.Add(Cards.Card(Osd.Screensaver, "Blank screensaver",
            "Windows' own screensaver set to Blank: every screen goes pure black after this long without input, even when ScreenShift isn't running. " +
            "Games and videos that keep the screen awake hold it off by themselves.",
            Cards.Row(_ssMinutes, _ssToggle), descRef: d => _ssDesc = d));

        _ssLock = Cards.Toggle(false, on => { if (!_oledExtrasLoading) Screensaver.LockOnResume = on; });
        OledExtras.Children.Add(Cards.Card("", "Lock the PC when the screensaver ends",
            "Windows asks for your PIN or password when you come back (\"On resume, display logon screen\").",
            Cards.Row(Cards.Button("Preview", Screensaver.Preview), _ssLock)));

        OledExtras.Children.Add(Cards.Header("Turn screens off"));
        _offAfter = Cards.Combo(OffMinutes.Select(m => (Min(m), m)), 0, m =>
        {
            if (_oledExtrasLoading) return;
            ScreenPower.OffAfterMinutes = m;
            Log.Write($"Screen-off timeout set to {m} min");
        }, 110);
        OledExtras.Children.Add(Cards.Card(Osd.Sleep, "Turn screens off after",
            "Windows' power setting (when plugged in). The screens really switch off, so an OLED's pixels rest and it can run its own pixel refresh. Any input wakes them.",
            _offAfter));

        _sleepMode = Cards.Toggle(S.BlackoutSleepsScreens, on =>
        {
            S.BlackoutSleepsScreens = on;
            App.Current2.ApplyBlackoutSettings();
            App.Current2.SaveSettings();
        });
        OledExtras.Children.Add(Cards.Card("", "Idle black-out turns screens off instead",
            "When the idle black-out kicks in, every screen is switched off (display sleep) instead of covered with black. " +
            "Waking takes a second or two while the screens re-sync, and it applies to all screens, not just the ticked ones.",
            _sleepMode));

        OledExtras.Children.Add(Cards.Card("", "Turn screens off now", "Switches every screen off until you move the mouse or press a key.",
            Cards.Button("Turn off", ScreenPower.SleepDisplays, minWidth: 90)));

        BuildOledText();

        _allTaskbars = Cards.Toggle(true, on =>
        {
            if (_oledExtrasLoading) return;
            try { Core.Taskbar.OnAllDisplays = on; Osd.Show(on ? "Taskbar on every screen" : "Taskbar only on the main display", Osd.Taskbar); }
            catch (Exception ex) { Log.Write("Taskbar on all displays failed: " + ex.Message); }
        });
        TaskbarExtras.Children.Add(Cards.Card("\uE7F4", "Show the taskbar on all screens",
            "Windows' own setting. Turn it off to keep the taskbar only on the main display, so an OLED next to it never shows one.", _allTaskbars));
    }

    // ------------------------------------------------------------ text

    CheckBox? _textFix;
    readonly StackPanel _textScreens = new() { Margin = new Thickness(0, 10, 0, 0) };

    void BuildOledText()
    {
        OledExtras.Children.Add(Cards.Header("Text on OLED"));
        _textFix = Cards.Toggle(S.OledText.Enabled, on => App.Current2.SetOledText(on));
        OledExtras.Children.Add(Cards.Card("\uE8D2", "Fix colored edges on text",
            "Windows sharpens text with ClearType, which expects red, green and blue stripes side by side. Older OLED panels lay their pixels out differently, so letters get green, red or purple edges. " +
            "If you don't see colored edges on text, you don't need this. " +
            "Apps have to be restarted to pick it up, some only after signing out. Chrome, Edge and other apps that draw their own text may need their own setting.",
            _textFix, _textScreens));

        void Update() { if (S.OledText.Enabled) App.Current2.SetOledText(true); else App.Current2.SaveSettings(); }
        OledExtras.Children.Add(Cards.Card("\uE8D3", "Text smoothing",
            "\"No color\" removes the edges completely. \"Less color\" keeps some ClearType sharpness with faint edges.",
            Cards.Combo(new[] { ("No color (recommended)", TextFixMode.NoFringes), ("Less color, sharper", TextFixMode.Softer) }, S.OledText.Mode, m => { S.OledText.Mode = m; Update(); }, 210)));
        OledExtras.Children.Add(Cards.Card("\uE8DD", "Text strength",
            "Makes letters a little darker and bolder when they look thin without ClearType.",
            Cards.Combo(new[] { ("Normal", TextWeight.Normal), ("Stronger", TextWeight.Strong), ("Strongest", TextWeight.Strongest) }, S.OledText.Weight, w => { S.OledText.Weight = w; Update(); }, 210)));
        App.Current2.PictureChanged += () => { if (_textFix != null) _textFix.IsChecked = S.OledText.Enabled; };
    }

    void LoadOledText()
    {
        _textFix!.IsChecked = S.OledText.Enabled;
        var screens = Monitors.Identify().OrderBy(i => i.Key).Select(i => (i.Value.DevicePath, i.Value.Name)).ToList();
        foreach (var path in S.OledText.Screens)
            if (!screens.Any(x => x.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
                screens.Add((path, (S.Profiles.SelectMany(p => p.Monitors).FirstOrDefault(m => m.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Name ?? "Screen") + " (off right now)"));
        _textScreens.Children.Clear();
        _textScreens.Visibility = screens.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (screens.Count < 2) return;
        _textScreens.Children.Add(Cards.Desc("Tick your OLED screens, or none for all of them. Older apps have one setting for the whole PC, which follows the main display.", 0));
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (path, name) in screens)
        {
            var cb = new CheckBox { Content = name, Tag = path, Margin = new Thickness(0, 0, 24, 0), IsChecked = S.OledText.Screens.Contains(path, StringComparer.OrdinalIgnoreCase) };
            cb.Click += (_, _) =>
            {
                S.OledText.Screens = wrap.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                if (S.OledText.Enabled) App.Current2.SetOledText(true); else App.Current2.SaveSettings();
            };
            wrap.Children.Add(cb);
        }
        _textScreens.Children.Add(wrap);
    }

    void LoadOledExtras()
    {
        if (_ssToggle == null) return;
        _oledExtrasLoading = true;
        try
        {
            _ssToggle.IsChecked = Screensaver.IsBlankOn;
            SelectNearest(_ssMinutes!, Screensaver.TimeoutMinutes);
            _ssLock!.IsChecked = Screensaver.LockOnResume;
            SelectNearest(_offAfter!, ScreenPower.OffAfterMinutes);
            _sleepMode!.IsChecked = S.BlackoutSleepsScreens;
            _allTaskbars!.IsChecked = Core.Taskbar.OnAllDisplays;
            LoadOledText();
            bool policy = Screensaver.ManagedByPolicy;
            _ssToggle.IsEnabled = _ssMinutes!.IsEnabled = _ssLock.IsEnabled = !policy;
            if (_ssDesc != null)
            {
                var other = Screensaver.OtherName;
                _ssDesc.Text = policy
                    ? "Your organization manages the screensaver on this PC, so it can't be changed here."
                    : "Windows' own screensaver set to Blank: every screen goes pure black after this long without input, even when ScreenShift isn't running. " +
                      "Games and videos that keep the screen awake hold it off by themselves." +
                      (other != null ? $" Right now the \"{other}\" screensaver is set; turning this on replaces it, and turning it off puts it back." : "");
            }
        }
        catch (Exception ex) { Log.Write("OLED extras load failed: " + ex.Message); }
        finally { _oledExtrasLoading = false; }
    }

    static void SelectNearest(ComboBox box, int value)
    {
        var items = box.Items.Cast<ComboBoxItem>().ToList();
        int idx = items.FindIndex(i => (int)i.Tag >= value);
        box.SelectedIndex = idx < 0 ? items.Count - 1 : idx;
    }
}
