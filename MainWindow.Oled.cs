using System.Windows;
using System.Windows.Controls;
using ScreenShift.Core;
using ScreenShift.UI;

namespace ScreenShift;

/// <summary>OLED care page: screensaver, idle dim, real screen-off, desktop icons, and OLED text tuning.</summary>
public partial class MainWindow
{
    CheckBox? _ssToggle, _ssLock, _sleepMode, _idleDimToggle, _allTaskbars, _hideIcons;
    ComboBox? _ssMinutes, _offAfter, _idleDimPct;
    TextBlock? _ssDesc;
    bool _oledExtrasLoading;

    static readonly int[] SaverMinutes = [1, 2, 3, 5, 10, 15, 20, 30, 45, 60];
    static readonly int[] OffMinutes = [0, 1, 2, 3, 5, 10, 15, 20, 30, 45, 60, 120];
    static readonly int[] DimPercents = [10, 20, 30, 40, 50];

    static string Min(int m) => m == 0 ? "Never" : m < 60 ? $"{m} min" : m == 60 ? "1 hour" : $"{m / 60} hours";

    void BuildOledExtras()
    {
        // Idle dim before full blackout
        _idleDimPct = Cards.Combo(DimPercents.Select(p => ($"Dim to {p}%", p)), S.IdleDimPercent, p =>
        {
            if (_oledExtrasLoading) return;
            S.IdleDimPercent = p;
            App.Current2.ApplyBlackoutSettings();
            App.Current2.SaveSettings();
        }, 125);
        _idleDimPct.Margin = new Thickness(0, 0, 16, 0);
        _idleDimToggle = Cards.Toggle(S.IdleDim, on =>
        {
            if (_oledExtrasLoading) return;
            S.IdleDim = on;
            App.Current2.ApplyBlackoutSettings();
            App.Current2.SaveSettings();
        });
        OledExtras.Children.Add(Cards.Card(Osd.Brightness, "Dim screens before idle black-out",
            "Halfway to the idle black-out timeout, dims the chosen screens (via DDC/CI brightness or Windows SDR white in HDR mode) and restores them immediately when you move the mouse.",
            Cards.Row(_idleDimPct, _idleDimToggle)));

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

        _hideIcons = Cards.Toggle(false, on =>
        {
            if (_oledExtrasLoading) return;
            try { DesktopIcons.Hidden = on; Osd.Show(on ? "Desktop icons hidden" : "Desktop icons shown", Osd.Check); }
            catch (Exception ex) { Log.Write("Desktop icons toggle failed: " + ex.Message); }
        });
        TaskbarExtras.Children.Add(Cards.Card("\uE8A9", "Hide desktop icons",
            "Hides static shortcut icons on the desktop so they don't sit on an OLED panel all day. Reversible anytime.", _hideIcons));
    }

    // ------------------------------------------------------------ text

    CheckBox? _textFix;
    ComboBox? _textPreset, _textGdi;
    Slider? _textGamma, _textContrast;
    TextBlock? _textGammaVal, _textContrastVal, _textLiveDesc, _textTipsDesc;
    Button? _ffBtn;
    readonly StackPanel _textScreens = new() { Margin = new Thickness(0, 10, 0, 0) };
    bool _textLoading;

    void BuildOledText()
    {
        OledExtras.Children.Add(Cards.Header("Text on OLED"));
        _textFix = Cards.Toggle(S.OledText.Enabled, on => { App.Current2.SetOledText(on); LoadOledText(); });
        var tunerBtn = Cards.Button("Live text tuner…", OpenOledTextTuner, accent: true);
        OledExtras.Children.Add(Cards.Card("\uE8D2", "Fix colored edges on text",
            "Windows ClearType assumes RGB stripes side by side; QD-OLED (triangular RGB) and WOLED (RWBG/RGWB) panels get colored fringes. " +
            "Tunes DirectWrite per screen (subpixel geometry, ClearType level, gamma edge-blending and stem contrast). Use the Live text tuner to compare Dark & Light mode 1:1 without restarting apps.",
            Cards.Row(tunerBtn, _textFix), _textScreens));

        void ApplyIfOn()
        {
            if (_textLoading) return;
            if (S.OledText.Enabled) App.Current2.SetOledText(true);
            else App.Current2.SaveSettings();
            RefreshTextDiagnostics();
        }

        _textPreset = Cards.Combo(new[]
        {
            ("QD-OLED (triangular RGB — grayscale + γ 1.90)", OledPanelPreset.QdOled),
            ("WOLED (RWBG/RGWB — grayscale + crisp stems)", OledPanelPreset.Woled),
            ("WOLED sharp (35% ClearType + γ 1.80)", OledPanelPreset.WoledSharp),
            ("BGR panel (invert ClearType to BGR)", OledPanelPreset.Bgr),
            ("Custom (tuned in Live text tuner)", OledPanelPreset.Custom),
        }, S.OledText.Preset, p =>
        {
            if (_textLoading || p == OledPanelPreset.Custom) return;
            S.OledText.ApplyPreset(p);
            SyncTextSliders();
            ApplyIfOn();
        }, 290);
        OledExtras.Children.Add(Cards.Card("\uE8D3", "Panel preset",
            "Picks subpixel geometry, ClearType level, gamma and contrast suited for your panel's physical subpixel layout.",
            _textPreset));

        // Gamma & stem contrast sliders right on the page
        _textGamma = new Slider { Minimum = 1000, Maximum = 2200, TickFrequency = 50, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        _textContrast = new Slider { Minimum = 0, Maximum = 300, TickFrequency = 10, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        _textGammaVal = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _textContrastVal = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _textGammaVal.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _textContrastVal.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        Grid MiniRow(string label, Slider sl, TextBlock val, Func<double, string> fmt, Action<int> set)
        {
            var r = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            r.ColumnDefinitions.Add(new ColumnDefinition());
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            var t = Cards.Title(label); t.VerticalAlignment = VerticalAlignment.Center;
            r.Children.Add(t);
            Grid.SetColumn(sl, 1); r.Children.Add(sl);
            Grid.SetColumn(val, 2); r.Children.Add(val);
            sl.ValueChanged += (_, e) =>
            {
                val.Text = fmt(e.NewValue);
                if (_textLoading) return;
                set((int)e.NewValue);
                S.OledText.Preset = OledPanelPreset.Custom;
                _textLoading = true; SelectPreset(OledPanelPreset.Custom); _textLoading = false;
                ApplyIfOn();
            };
            return r;
        }

        var fineBox = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        fineBox.Children.Add(MiniRow("Gamma (edge blend)", _textGamma, _textGammaVal, v => $"{v / 1000.0:0.00}", v => S.OledText.GammaLevel = v));
        fineBox.Children.Add(MiniRow("Stem contrast", _textContrast, _textContrastVal, v => $"{v:0}%", v =>
        {
            if (S.OledText.PixelStructure == 0) S.OledText.GrayscaleContrast = v;
            else S.OledText.EnhancedContrast = v;
        }));
        OledExtras.Children.Add(Cards.Card("\uE8DD", "Gamma & stem weight",
            "Gamma controls how glyph edges blend (1.8–2.0 tames QD-OLED dark-mode green/magenta edges). Higher stem contrast makes thin letters bolder without ClearType.",
            below: fineBox));

        _textGdi = Cards.Combo(new[]
        {
            ("Keep ClearType (recommended — avoids jagged dialogs)", LegacyGdiMode.KeepClearType),
            ("Standard grayscale (whole PC when OLED is main)", LegacyGdiMode.StandardGrayscale),
        }, S.OledText.LegacyGdi, m => { S.OledText.LegacyGdi = m; ApplyIfOn(); }, 310);
        OledExtras.Children.Add(Cards.Card("\uE756", "Classic Win32 (GDI) apps",
            "Modern apps (Windows 11 UI, Chrome, Edge, VS Code, Electron) use DirectWrite per screen. Legacy Win32 dialogs use one global GDI setting — Standard grayscale removes fringes there too, but looks rougher at 100% scaling.",
            _textGdi));

        // App helpers + live DirectWrite readback
        _ffBtn = Cards.Button("Apply to Firefox", ToggleFirefox);
        var vsBtn = Cards.Button("Copy VS Code tip", () =>
        {
            Clipboard.SetText("\"editor.fontWeight\": \"500\",\n\"terminal.integrated.gpuAcceleration\": \"on\"");
            Osd.Show("Copied VS Code OLED font settings to clipboard", Osd.Check);
        });
        var expBtn = Cards.Button("Restart Explorer", () =>
        {
            OledText.RestartExplorer();
            Osd.Show("Restarted Windows Explorer to refresh taskbar and shell text", Osd.Check, seconds: 3);
        });
        var diagPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        _textLiveDesc = Cards.Desc("", 0);
        _textTipsDesc = Cards.Desc("", 6);
        _textTipsDesc.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        diagPanel.Children.Add(_textLiveDesc);
        diagPanel.Children.Add(_textTipsDesc);
        var helperRow = Cards.Row(_ffBtn, vsBtn, expBtn);
        helperRow.Margin = new Thickness(0, 10, 0, 0);
        diagPanel.Children.Add(helperRow);

        OledExtras.Children.Add(Cards.Card("\uE946", "Live DirectWrite status & app helpers",
            "Shows what Windows DirectWrite actually resolves per monitor right now, plus reversible helpers for Firefox and Windows Explorer.",
            below: diagPanel));

        App.Current2.PictureChanged += () => { if (_textFix != null) LoadOledText(); };
    }

    void OpenOledTextTuner()
    {
        var dlg = new OledTextTunerWindow(this, S.OledText, () =>
        {
            App.Current2.SetOledText(true);
            LoadOledText();
        });
        dlg.ShowDialog();
    }

    void ToggleFirefox()
    {
        var profiles = OledText.FirefoxProfiles();
        if (profiles.Count == 0) { Osd.Show("No Firefox profile found on this PC", Osd.Error); return; }
        bool patched = OledText.IsFirefoxPatched();
        int n = OledText.SetFirefoxTuning(S.OledText, !patched);
        Osd.Show(!patched ? $"Applied OLED text settings to {n} Firefox profile(s). Restart Firefox." : $"Removed ScreenShift settings from {n} Firefox profile(s).", Osd.Check, seconds: 4);
        RefreshTextDiagnostics();
    }

    void SelectPreset(OledPanelPreset p)
    {
        if (_textPreset == null) return;
        for (int i = 0; i < _textPreset.Items.Count; i++)
            if (_textPreset.Items[i] is ComboBoxItem { Tag: OledPanelPreset v } && v == p) { _textPreset.SelectedIndex = i; return; }
    }

    void SyncTextSliders()
    {
        _textLoading = true;
        try
        {
            SelectPreset(S.OledText.Preset);
            if (_textGamma != null) { _textGamma.Value = Math.Clamp(S.OledText.GammaLevel > 0 ? S.OledText.GammaLevel : 1900, 1000, 2200); _textGammaVal!.Text = $"{_textGamma.Value / 1000.0:0.00}"; }
            if (_textContrast != null)
            {
                int c = S.OledText.PixelStructure == 0 ? S.OledText.GrayscaleContrast : S.OledText.EnhancedContrast;
                _textContrast.Value = Math.Clamp(c, 0, 300);
                _textContrastVal!.Text = $"{_textContrast.Value:0}%";
            }
            if (_textGdi != null)
            {
                for (int i = 0; i < _textGdi.Items.Count; i++)
                    if (_textGdi.Items[i] is ComboBoxItem { Tag: LegacyGdiMode m } && m == S.OledText.LegacyGdi) { _textGdi.SelectedIndex = i; break; }
            }
        }
        finally { _textLoading = false; }
    }

    void RefreshTextDiagnostics()
    {
        if (_textLiveDesc == null || _textTipsDesc == null || _ffBtn == null) return;
        var live = OledText.LiveStatus();
        _textLiveDesc.Text = live.Count == 0
            ? "No active screens detected."
            : string.Join(Environment.NewLine, live.Select(x => $"{x.Name} ({Math.Round(x.Scale * 100)}%): {x.Params?.Summary ?? "unavailable"}"));

        var tips = OledText.Tips(S.OledText);
        _textTipsDesc.Text = string.Join(Environment.NewLine, tips);
        _textTipsDesc.Visibility = tips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool hasFf = OledText.FirefoxProfiles().Count > 0;
        _ffBtn.IsEnabled = hasFf;
        _ffBtn.Content = !hasFf ? "Firefox not found" : OledText.IsFirefoxPatched() ? "Revert Firefox user.js" : "Apply to Firefox";
    }

    void LoadOledText()
    {
        _textLoading = true;
        try
        {
            _textFix!.IsChecked = S.OledText.Enabled;
            SyncTextSliders();
            var screens = Monitors.Identify().OrderBy(i => i.Key).Select(i => (i.Value.DevicePath, i.Value.Name)).ToList();
            foreach (var path in S.OledText.Screens)
                if (!screens.Any(x => x.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
                    screens.Add((path, (S.Profiles.SelectMany(p => p.Monitors).FirstOrDefault(m => m.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Name ?? "Screen") + " (off right now)"));
            _textScreens.Children.Clear();
            _textScreens.Visibility = screens.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (screens.Count >= 2)
            {
                _textScreens.Children.Add(Cards.Desc("Tick your OLED screens, or none for all of them. DirectWrite settings apply per screen.", 0));
                var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var (path, name) in screens)
                {
                    var cb = new CheckBox { Content = name, Tag = path, Margin = new Thickness(0, 0, 24, 0), IsChecked = S.OledText.Screens.Contains(path, StringComparer.OrdinalIgnoreCase) };
                    cb.Click += (_, _) =>
                    {
                        S.OledText.Screens = wrap.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                        if (S.OledText.Enabled) App.Current2.SetOledText(true); else App.Current2.SaveSettings();
                        RefreshTextDiagnostics();
                    };
                    wrap.Children.Add(cb);
                }
                _textScreens.Children.Add(wrap);
            }
            RefreshTextDiagnostics();
        }
        finally { _textLoading = false; }
    }

    void LoadOledExtras()
    {
        if (_ssToggle == null) return;
        _oledExtrasLoading = true;
        try
        {
            _idleDimToggle!.IsChecked = S.IdleDim;
            SelectNearest(_idleDimPct!, S.IdleDimPercent);
            _ssToggle.IsChecked = Screensaver.IsBlankOn;
            SelectNearest(_ssMinutes!, Screensaver.TimeoutMinutes);
            _ssLock!.IsChecked = Screensaver.LockOnResume;
            SelectNearest(_offAfter!, ScreenPower.OffAfterMinutes);
            _sleepMode!.IsChecked = S.BlackoutSleepsScreens;
            _allTaskbars!.IsChecked = Core.Taskbar.OnAllDisplays;
            _hideIcons!.IsChecked = DesktopIcons.Hidden;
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
