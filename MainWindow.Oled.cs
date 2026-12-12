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

        _allTaskbars = Cards.Toggle(true, on =>
        {
            if (_oledExtrasLoading) return;
            try { Core.Taskbar.OnAllDisplays = on; Osd.Show(on ? "Taskbar on every screen" : "Taskbar only on the main display", Osd.Taskbar); }
            catch (Exception ex) { Log.Write("Taskbar on all displays failed: " + ex.Message); }
        });
        TaskbarExtras.Children.Add(Cards.Card("\uE7F4", "Show the taskbar on all screens",
            "Windows' own setting. Turn it off to keep the taskbar only on the main display, so an OLED next to it never shows one.", _allTaskbars));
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
