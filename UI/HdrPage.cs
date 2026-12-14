using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenShift.Core;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Core.Vrr;

namespace ScreenShift.UI;

/// <summary>"HDR tuning": fixes the washed-out HDR desktop, measures the screen and tunes the HDR picture, per screen.</summary>
public sealed class HdrPage : StackPanel
{
    static AppSettings S => App.Settings;
    readonly MainWindow _host;
    readonly StackPanel _body = new();
    readonly DispatcherTimer _soon, _whiteSoon;
    List<HdrTarget> _targets = [];
    string? _selected;        // device path
    double _white;
    bool _applying, _again;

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

        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(); };
        App.Current2.DisplaysChanged += () => { if (IsVisible) _ = Load(); };
        App.Current2.HdrChanged += () => { if (IsVisible) _ = Load(); };
        App.Current2.PictureChanged += () => { if (IsVisible && !_soon.IsEnabled && !_applying) _ = Load(); };
    }

    HdrTarget? Target => _targets.FirstOrDefault(t => t.DevicePath == _selected);

    void Changed() { _soon.Stop(); _soon.Start(); }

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

    void Build(HdrTarget t, HdrTune s, HdrProfileData? basis)
    {
        void Add(UIElement e) => _body.Children.Add(e);

        // ---- which screen, on/off
        if (_targets.Count > 1)
            Add(Cards.Card(Osd.Display, "Screen", "Every screen has its own tuning.",
                Cards.Combo(_targets.Select(x => (x.Name + (x.On ? "" : " (HDR off)"), x.DevicePath)), t.DevicePath, p => { _selected = p; _ = Load(); }, 240)));
        if (!t.On)
            Add(Cards.Card(Osd.Hdr, "HDR is off on this screen", "The tuning is stored and takes effect whenever HDR is on, for example while a game runs. Turn HDR on to see what you're changing.",
                Cards.Button("Turn HDR on", async () => { await Task.Run(() => Hdr.Set(true, [t.DevicePath])); App.Current2.RaiseHdrChanged(); }, accent: true)));

        var master = Cards.Toggle(s.Enabled, async on =>
        {
            s.Enabled = on;
            await Apply();
            _ = Load();
        });
        Add(Cards.Card("", $"Tune HDR on {t.Name}",
            "Installs an HDR color profile for this screen, the same kind the Windows HDR Calibration app makes. It builds on the profile you use now" +
            (s.BaseProfile != null || basis != null ? $" ({Path.GetFileNameWithoutExtension(s.BaseProfile ?? HdrTuner.ActiveProfile(t))})" : "") +
            " and puts that one back when you turn this off. Flip it to compare before and after.", master));

        // ---- desktop
        Add(Cards.Header("Desktop and normal (SDR) content"));
        var white = new Slider { Minimum = 80, Maximum = 480, Value = Math.Clamp(_white, 80, 480), TickFrequency = 4, IsSnapToTickEnabled = true, IsEnabled = t.On };
        Add(Cards.Card(Osd.Brightness, "Brightness of normal content", null, below: Rows(
            SliderRow("SDR white", white, v => $"{v:0} nits", v => { _white = v; _whiteSoon.Stop(); _whiteSoon.Start(); }),
            Cards.Desc("Windows' own \"SDR content brightness\". 200 nits matches a normal office monitor, 100 to 120 a dark room. Works without the tuning above.", 4))));

        var curve = Cards.Combo(new[] { ("Windows (off)", SdrGamma.Windows), ("Gamma 2.2 (recommended)", SdrGamma.Gamma22), ("Gamma 2.4 (dark room)", SdrGamma.Gamma24) }, s.Gamma,
            g => { s.Gamma = g; Changed(); }, 230);
        var inGames = new CheckBox { Content = "Also while a game from your list runs", IsChecked = s.GammaInGames, Margin = new Thickness(0, 8, 0, 0) };
        inGames.Click += (_, _) => { s.GammaInGames = inGames.IsChecked == true; Changed(); };
        Add(Cards.Card("", "Fix the washed-out desktop",
            "In HDR mode Windows shows normal content with a curve that lifts the shadows, so the desktop, web pages and videos look grey and flat next to SDR mode. This brings the dark tones back down.",
            curve, Rows(inGames, Cards.Desc("The fix can't tell a game's HDR picture from the desktop and would darken the game's shadows too, so it pauses while a listed game runs. Tick this for SDR games that look washed out.", 4))));

        // ---- the screen
        Add(Cards.Header("What this screen can do"));
        var (min, peak, full) = HdrTuner.Limits(s, basis, t);
        string source = s.PeakNits > 0 ? "measured here" : basis is { PeakNits: > 0 and < 10000 } ? "from your current profile" : "reported by the screen";
        var buttons = Cards.Row(Cards.Button("Measure…", () => Measure(t, s)));
        if (s.PeakNits > 0) buttons.Children.Insert(0, Cards.Button("Forget", () => { s.PeakNits = s.FullFrameNits = s.MinNits = 0; Changed(); _ = Load(); }));
        if (buttons.Children.Count > 1) ((FrameworkElement)buttons.Children[1]).Margin = new Thickness(8, 0, 0, 0);
        buttons.IsEnabled = t.On;
        Add(Cards.Card("", "Brightness limits",
            $"Brightest highlight {peak:0} nits, whole screen {full:0} nits, darkest {min:0.####} nits ({source}). Games use these to place highlights and shadows. " +
            "Measuring shows test pictures on the screen and takes about a minute." + (t.On ? "" : " Turn HDR on first."), buttons));

        var rolls = new[] { 0, 1000, 2000, 4000, 10000 }.Select(n => (n == 0 ? "Off" : $"Games sending up to {n:N0} nits", n));
        Add(Cards.Card("", "Squeeze highlights that are too bright",
            "For games that ignore the screen's limit and lose detail in bright skies and explosions. Bends only the highlights so they fit. Leave it off for games with a correct peak brightness setting.",
            Cards.Combo(rolls, s.RollOff, v => { s.RollOff = v; Changed(); }, 260)));

        // ---- look
        Add(Cards.Header("Picture"));
        var sliders = new List<Slider>();
        Grid Look(string label, int value, Action<int> set, string low, string high)
        {
            var sl = new Slider { Minimum = -100, Maximum = 100, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true, ToolTip = $"Left: {low}. Right: {high}. Double-click for 0" };
            sl.MouseDoubleClick += (_, _) => sl.Value = 0;
            sliders.Add(sl);
            return SliderRow(label, sl, v => v == 0 ? "0" : $"{v:+0;-0}", v => { set((int)v); Changed(); });
        }
        var reset = Cards.Button("Reset picture", () => { foreach (var sl in sliders) sl.Value = 0; });
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 12, 0, 0);
        Add(Cards.Card("", "Adjust everything on this screen", "For taste, or for a game without good HDR settings of its own. Double-click a slider to put it back to 0.", below: Rows(
            Look("Brightness", s.Brightness, v => s.Brightness = v, "darker", "brighter"),
            Look("Contrast", s.Contrast, v => s.Contrast = v, "flatter", "punchier"),
            Look("Shadows", s.Shadows, v => s.Shadows = v, "deeper", "more visible"),
            Look("Highlights", s.Highlights, v => s.Highlights = v, "softer", "brighter"),
            Look("Saturation", s.Saturation, v => s.Saturation = v, "paler", "stronger colors"),
            Look("Temperature", s.Temperature, v => s.Temperature = v, "cooler", "warmer"),
            Look("Tint", s.Tint, v => s.Tint = v, "magenta", "green"),
            reset)));

        // ---- Windows
        Add(Cards.Header("Windows"));
        Add(Cards.Card("", "Auto HDR",
            "Windows' own switch: expands DirectX 11 and 12 games that only have SDR to HDR. For games started afterwards.",
            Cards.Toggle(WindowsGraphics.AutoHdr, on => WindowsGraphics.AutoHdr = on)));
        Add(Cards.Card("", "Color profiles in Windows", "Opens Windows' Color Management, which lists every installed profile, including ScreenShift's.",
            Cards.Button("Open", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("colorcpl.exe") { UseShellExecute = true })?.Dispose(); } catch { } })));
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
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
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
