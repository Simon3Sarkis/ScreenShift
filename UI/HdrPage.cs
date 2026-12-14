using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ScreenShift.Core;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Core.Vrr;

namespace ScreenShift.UI;

/// <summary>"HDR tuning": fixes the washed-out HDR desktop, measures the screen, manages presets, and tunes the HDR picture per screen.</summary>
public sealed class HdrPage : StackPanel
{
    static AppSettings S => App.Settings;
    readonly MainWindow _host;
    readonly StackPanel _body = new();
    readonly DispatcherTimer _soon, _whiteSoon;
    List<HdrTarget> _targets = [];
    string? _selected;        // device path
    double _white;
    bool _applying, _again, _comparing;
    HdrCurveGraph? _graph;

    public HdrPage(MainWindow host)
    {
        _host = host;
        Children.Add(Cards.PageTitle("HDR tuning"));
        var note = Cards.Desc("Changes the finished picture in the graphics card, so it works on the desktop, videos and every game without touching the game. " +
            "RenoDX works inside a game and can fix more there. You can use both: then leave the picture sliders here at 0.", 0);
        note.Margin = new Thickness(2, 0, 0, 12);
        Children.Add(note);
        Children.Add(_body);

        // Dragging a slider shouldn't install a new profile for every pixel of movement.
        _soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _soon.Tick += (_, _) => { _soon.Stop(); _ = Apply(); };
        _whiteSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _whiteSoon.Tick += (_, _) => { _whiteSoon.Stop(); if (Target is { } t) { double w = _white; Task.Run(() => HdrTuner.SetSdrWhite(t, w)); } Changed(); };

        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(); else if (_comparing) StopCompare(); };
        App.Current2.DisplaysChanged += () => { if (IsVisible) _ = Load(); };
        App.Current2.HdrChanged += () => { if (IsVisible) _ = Load(); };
        App.Current2.PictureChanged += () => { if (IsVisible && !_soon.IsEnabled && !_applying && !_comparing) _ = Load(); };
    }

    HdrTarget? Target => _targets.FirstOrDefault(t => t.DevicePath == _selected);

    void Changed() { _comparing = false; _soon.Stop(); _soon.Start(); }

    void StopCompare()
    {
        if (!_comparing) return;
        _comparing = false;
        if (Target is { } t) _ = App.Current2.ApplyTune(t);
    }

    /// <summary>Installs the current choices. Changes made meanwhile are applied right after, so only one profile swap runs at a time.</summary>
    async Task Apply()
    {
        if (_applying) { _again = true; return; }
        if (Target is not { } t) return;
        _applying = true;
        try
        {
            do
            {
                _again = false;
                var err = await App.Current2.ApplyTune(t);
                if (err != null) { Osd.Show(err, Osd.Error, seconds: 5); break; }
            } while (_again);
        }
        finally { _applying = false; }
    }

    async Task Load()
    {
        var all = await Task.Run(HdrTuner.Targets);
        _targets = all.Where(t => t.Supported && t.DevicePath.Length > 0).ToList();
        if (Target == null) _selected = (_targets.FirstOrDefault(t => t.On) ?? _targets.FirstOrDefault())?.DevicePath;
        _body.Children.Clear();
        _graph = null;
        if (Target is not { } t)
        {
            _body.Children.Add(Cards.Card(Osd.Hdr, "No HDR screen is on", "Connect or turn on a screen that supports HDR to tune it."));
            return;
        }
        _white = HdrTuner.SdrWhite(t);
        var s = App.Current2.TuneFor(t);
        var basis = HdrTuner.LoadProfile(HdrTuner.IsOurs(HdrTuner.ActiveProfile(t)) ? s.BaseProfile : HdrTuner.ActiveProfile(t));
        Build(t, s, basis);
    }

    static List<HdrLookPreset> AllPresets() => [.. HdrPresets.BuiltIn, .. S.HdrPresets];

    void Build(HdrTarget t, HdrTune s, HdrProfileData? basis)
    {
        void Add(UIElement e) => _body.Children.Add(e);
        var (min, peak, full) = HdrTuner.Limits(s, basis, t);
        void RefreshGraph() => _graph?.Update(s, _white > 0 ? _white : 200, peak, min, HdrTuner.ShouldApplySdrCurve(s));

        // ---- which screen, on/off
        if (_targets.Count > 1)
            Add(Cards.Card(Osd.Display, "Screen", "Every screen has its own tuning.",
                Cards.Combo(_targets.Select(x => (x.Name + (x.On ? "" : " (HDR off)"), x.DevicePath)), t.DevicePath, p => { _selected = p; _ = Load(); }, 240)));
        if (!t.On)
            Add(Cards.Card(Osd.Hdr, "HDR is off on this screen", "The tuning is stored and takes effect whenever HDR is on, for example while a game runs. Turn HDR on to see what you're changing.",
                Cards.Button("Turn HDR on", async () => { await Task.Run(() => Hdr.Set(true, [t.DevicePath])); App.Current2.RaiseHdrChanged(); }, accent: true)));

        var hkBox = new HotkeyBox { Margin = new Thickness(0, 0, 12, 0), Width = 160 };
        _host.SetupKey(hkBox, App.HkHdrTuning, () => S.HdrTuningHotkey, k => S.HdrTuningHotkey = k);
        var master = Cards.Toggle(s.Enabled, async on =>
        {
            s.Enabled = on;
            await Apply();
            _ = Load();
        });
        Add(Cards.Card("", $"Tune HDR on {t.Name}",
            "Installs an HDR color profile for this screen, the same kind the Windows HDR Calibration app makes. It builds on the profile you use now" +
            (s.BaseProfile != null || basis != null ? $" ({Path.GetFileNameWithoutExtension(s.BaseProfile ?? HdrTuner.ActiveProfile(t))})" : "") +
            " and puts that one back when you turn this off.", Cards.Row(hkBox, master)));

        // ---- presets & A/B compare
        var presets = AllPresets();
        var presetItems = new List<(string, string)> { ("Custom / current", "") };
        presetItems.AddRange(presets.Select(p => (p.Name, p.Name)));
        string currentPreset = presets.Any(p => p.Name.Equals(s.ActivePreset, StringComparison.OrdinalIgnoreCase)) ? s.ActivePreset! : "";
        var presetCombo = Cards.Combo(presetItems, currentPreset, name =>
        {
            if (name.Length == 0) return;
            var p = AllPresets().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (p == null) return;
            s.ApplyLook(p);
            Changed();
            _ = Load();
        }, 220);

        var saveBtn = Cards.Button("Save preset…", () => SavePreset(s));
        var delBtn = Cards.Button("Delete", () =>
        {
            if (S.HdrPresets.RemoveAll(p => p.Name.Equals(s.ActivePreset, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                s.ActivePreset = null;
                App.Current2.SaveSettings();
                _ = Load();
            }
        });
        delBtn.Visibility = S.HdrPresets.Any(p => p.Name.Equals(s.ActivePreset, StringComparison.OrdinalIgnoreCase)) ? Visibility.Visible : Visibility.Collapsed;

        var compareBtn = new ToggleButton
        {
            Content = "Compare original", Height = 32, Padding = new Thickness(12, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center, IsChecked = _comparing, IsEnabled = t.On && s.Enabled,
            ToolTip = "Temporarily bypasses ScreenShift's tuning so you can compare before and after",
        };
        compareBtn.Click += async (_, _) =>
        {
            _comparing = compareBtn.IsChecked == true;
            if (_comparing) await Task.Run(() => HdrTuner.ApplyNeutral(t, s, forMeasuring: false));
            else await App.Current2.ApplyTune(t);
        };
        Add(Cards.Card("\uE728", "Presets & comparison",
            "Switch quickly between looks, or save your current sliders to bind per game in Games & HDR.",
            Cards.Row(presetCombo, saveBtn, delBtn, compareBtn)));

        // ---- desktop
        Add(Cards.Header("Desktop and normal (SDR) content"));
        var white = new Slider { Minimum = 80, Maximum = 480, Value = Math.Clamp(_white > 0 ? _white : 200, 80, 480), TickFrequency = 4, IsSnapToTickEnabled = true, IsEnabled = t.On };
        Add(Cards.Card(Osd.Brightness, "Brightness of normal content", null, below: Rows(
            SliderRow("SDR white", white, v => $"{v:0} nits", v => { _white = v; RefreshGraph(); _whiteSoon.Stop(); _whiteSoon.Start(); }),
            Cards.Desc("Windows' own \"SDR content brightness\". 200 nits matches a normal office monitor, 100 to 120 a dark room (also helps reduce OLED text fringing). Works without the tuning above.", 4))));

        var curve = Cards.Combo(new[]
        {
            ("Windows (off)", SdrGamma.Windows),
            ("Gamma 2.2 (recommended)", SdrGamma.Gamma22),
            ("Gamma 2.4 (dark room)", SdrGamma.Gamma24),
            ("BT.1886 (protect near-black)", SdrGamma.Bt1886),
        }, s.Gamma, g => { s.Gamma = g; s.ActivePreset = null; RefreshGraph(); Changed(); }, 250);

        var inGames = new CheckBox { Content = "Also while a game from your list runs", IsChecked = s.GammaInGames, Margin = new Thickness(0, 8, 0, 0) };
        inGames.Click += (_, _) => { s.GammaInGames = inGames.IsChecked == true; s.ActivePreset = null; RefreshGraph(); Changed(); };
        var pauseVideo = new CheckBox { Content = "Pause automatically during fullscreen HDR video (MPV, VLC, Plex, browsers)", IsChecked = s.PauseInVideo, Margin = new Thickness(0, 6, 0, 0) };
        pauseVideo.Click += (_, _) => { s.PauseInVideo = pauseVideo.IsChecked == true; s.ActivePreset = null; RefreshGraph(); Changed(); };
        var pauseNow = new CheckBox { Content = "Pause desktop curve right now (manual override for movies)", IsChecked = HdrTuner.PauseSdrCurve, Margin = new Thickness(0, 6, 0, 0) };
        pauseNow.Click += (_, _) => { HdrTuner.PauseSdrCurve = pauseNow.IsChecked == true; RefreshGraph(); Changed(); };

        Add(Cards.Card("", "Fix the washed-out desktop",
            "In HDR mode Windows shows normal content with the sRGB curve, which lifts shadows. Gamma 2.2 brings dark tones back down; BT.1886 uses your screen's black floor to avoid crushing 1–2% near-black detail.",
            curve, Rows(inGames, pauseVideo, pauseNow, Cards.Desc("Transitions smoothly at SDR white with no kink. Automatically pauses for games and fullscreen video unless changed above.", 4))));

        // ---- the screen
        Add(Cards.Header("What this screen can do"));
        string source = s.PeakNits > 0 ? "measured here" : basis is { PeakNits: > 0 and < 10000 } ? "from your current profile" : "reported by the screen";
        var buttons = Cards.Row(Cards.Button("Measure…", () => Measure(t, s)));
        if (s.PeakNits > 0) buttons.Children.Insert(0, Cards.Button("Forget", () => { s.PeakNits = s.FullFrameNits = s.MinNits = 0; Changed(); _ = Load(); }));
        if (buttons.Children.Count > 1) ((FrameworkElement)buttons.Children[1]).Margin = new Thickness(8, 0, 0, 0);
        buttons.IsEnabled = t.On;
        Add(Cards.Card("", "Brightness limits",
            $"Brightest highlight {peak:0} nits, whole screen {full:0} nits, darkest {min:0.####} nits ({source}). Games use these to place highlights and shadows. " +
            "Measuring shows test pictures (including 2%/10% window & near-black check) and takes about a minute." + (t.On ? "" : " Turn HDR on first."), buttons));

        var rolls = new[] { 0, 1000, 2000, 4000, 10000 }.Select(n => (n == 0 ? "Off" : $"Games sending up to {n:N0} nits", n));
        var softClip = new CheckBox
        {
            Content = "Soft-clip highlights at peak brightness when Brightness or Highlights are boosted",
            IsChecked = s.SoftClipPeak, Margin = new Thickness(0, 8, 0, 0),
        };
        softClip.Click += (_, _) => { s.SoftClipPeak = softClip.IsChecked == true; s.ActivePreset = null; RefreshGraph(); Changed(); };
        Add(Cards.Card("", "Squeeze highlights that are too bright",
            "For games that ignore the screen's limit and lose detail in bright skies and explosions. Bends only the highlights so they fit. Leave it off for games with a correct peak brightness setting.",
            Cards.Combo(rolls, s.RollOff, v => { s.RollOff = v; s.ActivePreset = null; RefreshGraph(); Changed(); }, 260), softClip));

        // ---- look + live EOTF curve
        Add(Cards.Header("Picture"));
        _graph = new HdrCurveGraph();
        RefreshGraph();

        var sliders = new List<(Slider Slider, double Default)>();
        Grid Look(string label, int value, Action<int> set, string low, string high, int minVal = -100, int maxVal = 100, Func<double, string>? fmt = null)
        {
            var sl = new Slider { Minimum = minVal, Maximum = maxVal, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true, ToolTip = $"Left: {low}. Right: {high}. Double-click for 0" };
            sl.MouseDoubleClick += (_, _) => sl.Value = 0;
            sliders.Add((sl, 0));
            return SliderRow(label, sl, fmt ?? (v => v == 0 ? "0" : $"{v:+0;-0}"), v => { set((int)v); s.ActivePreset = null; RefreshGraph(); Changed(); });
        }

        // Collapsible fine RGB gain (for removing OLED green/magenta panel tint)
        var rgbPanel = new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = (s.RedGain != 0 || s.GreenGain != 0 || s.BlueGain != 0) ? Visibility.Visible : Visibility.Collapsed,
        };
        rgbPanel.Children.Add(Look("Red gain", s.RedGain, v => s.RedGain = v, "less red", "more red", -50, 50));
        rgbPanel.Children.Add(Look("Green gain", s.GreenGain, v => s.GreenGain = v, "less green", "more green", -50, 50));
        rgbPanel.Children.Add(Look("Blue gain", s.BlueGain, v => s.BlueGain = v, "less blue", "more blue", -50, 50));

        var rgbToggle = Cards.Button(rgbPanel.Visibility == Visibility.Visible ? "Hide fine RGB balance" : "Fine RGB balance…", () => { });
        rgbToggle.Click += (_, _) =>
        {
            bool show = rgbPanel.Visibility != Visibility.Visible;
            rgbPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            rgbToggle.Content = show ? "Hide fine RGB balance" : "Fine RGB balance…";
        };
        var reset = Cards.Button("Reset picture", () => { foreach (var (sl, def) in sliders) sl.Value = def; });
        var footer = Cards.Row(reset, rgbToggle);
        footer.Margin = new Thickness(0, 12, 0, 0);

        Add(Cards.Card("", "Adjust everything on this screen",
            "For taste, or for a game without good HDR settings of its own. Black floor fixes raised grey blacks in games without crushing midtones. Double-click any slider to reset it.", below: Rows(
            _graph,
            Look("Black floor", s.BlackFloor, v => s.BlackFloor = v, "off", "deeper blacks (raised-black fix)", 0, 100,
                v => v <= 0 ? "Off" : $"{HdrCurve.BlackFloorNits((int)v):0.000} nits"),
            Look("Brightness", s.Brightness, v => s.Brightness = v, "darker", "brighter"),
            Look("Contrast", s.Contrast, v => s.Contrast = v, "flatter", "punchier"),
            Look("Shadows", s.Shadows, v => s.Shadows = v, "deeper", "more visible"),
            Look("Highlights", s.Highlights, v => s.Highlights = v, "softer", "brighter"),
            Look("Saturation", s.Saturation, v => s.Saturation = v, "paler", "stronger colors"),
            Look("Temperature", s.Temperature, v => s.Temperature = v, "cooler (bluer)", "warmer (amber)",
                fmt: v => v == 0 ? "6500 K" : $"{HdrCurve.KelvinFor((int)v)} K"),
            Look("Tint", s.Tint, v => s.Tint = v, "magenta", "green"),
            rgbPanel,
            footer)));

        // ---- Windows & SDR gamut clamp
        Add(Cards.Header("Windows & SDR color"));
        var primaries = Edid.Primaries(Edid.Read(t.DevicePath));
        string gamutDesc = primaries != null
            ? $"Clamps oversaturated wide-gamut OLED colors down to sRGB when HDR is off, using a Windows SDR MHC2 profile (works on NVIDIA, AMD and Intel). This panel's EDID gamut is {HdrIcc.GamutAreaRatio(primaries) * 100:0}% of sRGB."
            : "Clamps oversaturated wide-gamut colors to sRGB when HDR is off. EDID primaries couldn't be read for this screen.";
        var clampToggle = Cards.Toggle(s.SdrClamp, async on =>
        {
            s.SdrClamp = on;
            var err = await Task.Run(() => { if (on) return HdrTuner.ApplySdrClamp(t, s); HdrTuner.RemoveSdrClamp(t, s); return null; });
            App.Current2.SaveSettings();
            if (err != null) { s.SdrClamp = false; Osd.Show(err, Osd.Error, seconds: 5); _ = Load(); }
            else Osd.Show(on ? $"SDR sRGB clamp on ({t.Name})" : $"SDR sRGB clamp off ({t.Name})", Osd.Check);
        });
        clampToggle.IsEnabled = primaries != null;
        Add(Cards.Card("\uE790", "Clamp wide gamut to sRGB in SDR mode", gamutDesc, clampToggle));

        Add(Cards.Card("", "Auto HDR",
            "Windows' own switch: expands DirectX 11 and 12 games that only have SDR to HDR. For games started afterwards.",
            Cards.Toggle(WindowsGraphics.AutoHdr, on => WindowsGraphics.AutoHdr = on)));
        Add(Cards.Card("", "Color profiles in Windows", "Opens Windows' Color Management, which lists every installed profile, including ScreenShift's.",
            Cards.Button("Open", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("colorcpl.exe") { UseShellExecute = true })?.Dispose(); } catch { } })));
    }

    void SavePreset(HdrTune s)
    {
        var box = new TextBox { Text = s.ActivePreset ?? "My HDR preset", MinWidth = 260 };
        var w = new Window
        {
            Title = "Save HDR preset", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = _host, ShowInTaskbar = false,
            FontFamily = _host.FontFamily, FontSize = 14,
        };
        w.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        var ok = Cards.Button("Save", () => w.DialogResult = true, accent: true, minWidth: 90);
        ok.IsDefault = true;
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(Cards.Desc("Save the current sliders and curve as a reusable preset (also available per game in Games & HDR).", 0));
        box.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(box);
        var buttons = Cards.Row(ok, Cards.Button("Cancel", () => w.DialogResult = false, minWidth: 90));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(buttons);
        w.Content = panel;
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() != true) return;
        var name = box.Text.Trim();
        if (name.Length == 0) return;
        if (HdrPresets.BuiltIn.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Osd.Show("Choose a different name from a built-in preset", Osd.Error, seconds: 3);
            return;
        }
        S.HdrPresets.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        S.HdrPresets.Add(s.CaptureLook(name));
        s.ActivePreset = name;
        App.Current2.SaveSettings();
        Osd.Show($"Saved preset \"{name}\"", Osd.Check);
        _ = Load();
    }

    void Measure(HdrTarget t, HdrTune s) => HdrMeasureWindow.Open(t, s, _host, () => _ = Load());

    static StackPanel Rows(params UIElement[] rows)
    {
        var p = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var r in rows) p.Children.Add(r);
        return p;
    }

    internal static Grid SliderRow(string label, Slider slider, Func<double, string> show, Action<double> set)
    {
        var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        var title = Cards.Title(label);
        title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        slider.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        var text = new TextBlock { Text = show(slider.Value), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        slider.ValueChanged += (_, e) => { text.Text = show(e.NewValue); set(e.NewValue); };
        return row;
    }
}
