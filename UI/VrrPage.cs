using System.Windows;
using System.Windows.Controls;
using ScreenShift.Core;
using ScreenShift.Core.Vrr;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>"G-SYNC &amp; VRR": variable refresh per screen, NVIDIA's global settings, Windows' switches and the hidden driver values.</summary>
public sealed class VrrPage : StackPanel
{
    static AppSettings S => App.Settings;
    readonly MainWindow _host;
    readonly StackPanel _screens = new(), _global = new(), _hidden = new();
    readonly Dictionary<string, uint> _pending = [];   // chosen on the page, not written yet
    CheckBox? _winVrr, _winWindowed;
    TextBlock? _pendingText;
    Button? _applyNow, _applyLater, _undoAll;
    int _load;

    sealed record Screen(string Gdi, string DevicePath, string Name, double Hz, int MinHz, VrrInfo? Info, bool Nvidia);

    public VrrPage(MainWindow host)
    {
        _host = host;
        Children.Add(Cards.PageTitle("G-SYNC & VRR"));
        Children.Add(Cards.Header("Your screens", first: true));
        Children.Add(_screens);
        Children.Add(_global);

        Children.Add(Cards.Header("Windows"));
        _winVrr = Cards.Toggle(false, on => WindowsGraphics.VariableRefresh = on);
        Children.Add(Cards.Card("", "Variable refresh rate for more games",
            "Windows' own switch. Gives variable refresh to older fullscreen games that don't ask for it. Works with any graphics card, for games started afterwards.", _winVrr));
        _winWindowed = Cards.Toggle(false, on => WindowsGraphics.WindowedOptimizations = on);
        Children.Add(Cards.Card("", "Optimizations for windowed games",
            "Moves older windowed and borderless games to the modern way of showing frames: less delay, and variable refresh and Auto HDR work in a window too.", _winWindowed));
        Children.Add(_hidden);

        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(); };
        App.Current2.DisplaysChanged += () => { if (IsVisible) _ = Load(); };
    }

    async Task Load()
    {
        int run = ++_load;
        _winVrr!.IsChecked = WindowsGraphics.VariableRefresh;
        _winWindowed!.IsChecked = WindowsGraphics.WindowedOptimizations;

        var (screens, global, values, known) = await Task.Run(() =>
        {
            var list = new List<Screen>();
            try
            {
                var hz = DisplayProfiles.CaptureSnapshot().Monitors.GroupBy(m => m.DevicePath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().RefreshHz, StringComparer.OrdinalIgnoreCase);
                foreach (var (gdi, id) in Monitors.Identify())
                    list.Add(new(gdi, id.DevicePath, id.Name, hz.GetValueOrDefault(id.DevicePath), Edid.MinRefresh(Edid.Read(id.DevicePath)), NvVrr.Read(gdi), NvApi.Available && NvApi.DisplayId(gdi) != null));
            }
            catch (Exception ex) { Log.Write("VRR page: " + ex.Message); }
            return (list, NvDriverSettings.Read(NvDriverSettings.GsyncFeature, NvDriverSettings.GsyncRequest, NvDriverSettings.VSync, NvDriverSettings.MaxFps),
                    NvTweaks.Read(), NvApi.Available ? NvTweaks.KnownToDriver() : []);
        });
        if (run != _load) return;

        uint split = values.GetValueOrDefault(NvTweaks.FrameSplit, NvTweaks.SplitDefault);
        _screens.Children.Clear();
        foreach (var s in screens.OrderBy(s => s.Gdi)) _screens.Children.Add(ScreenCard(s, split));
        BuildGlobal(global, screens);
        BuildHidden(values, known);
    }

    // ------------------------------------------------------------ one screen

    UIElement ScreenCard(Screen s, uint split)
    {
        if (!s.Nvidia)
            return Cards.Card(Osd.Display, s.Name, "This screen isn't on an NVIDIA card, so variable refresh can't be set per screen here. " +
                "AMD: AMD Software > Gaming > Display > FreeSync. Intel: Intel Graphics Software > Display. The Windows switches below work with every card.");
        if (s.Info is { Possible: false })
            return Cards.Card(Osd.Display, s.Name, "The driver says variable refresh isn't possible on this screen as it's connected now. Check that it's turned on in the monitor's own menu (Adaptive Sync, FreeSync or G-SYNC).");

        var saved = S.VrrScreens.FirstOrDefault(v => v.DevicePath.Equals(s.DevicePath, StringComparison.OrdinalIgnoreCase)) ?? new VrrScreen { DevicePath = s.DevicePath, Name = s.Name };
        TextBlock? desc = null;

        void Describe()
        {
            int min = saved.MinHz > 0 ? saved.MinHz : s.MinHz;
            string range = min > 0 && s.Hz > 0 ? $"Follows the game from {min} to {s.Hz:0} Hz. " : "";
            string below = saved.VrrOff ? $"Runs at a fixed {s.Hz:0} Hz."
                : min <= 0 || s.Hz < min * 2 ? range + "Too narrow a range to show frames twice."
                : saved.NoDoubling ? range + $"Below {min} FPS frames aren't shown twice, so expect stutter or tearing there."
                : range + $"From about {LfcMath.DoublesBelow(s.Hz, min, split):0} FPS down, every frame is shown twice.";
            desc!.Text = below;
        }

        async void Changed()
        {
            S.VrrScreens.RemoveAll(v => v.DevicePath.Equals(s.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (!saved.IsDefault) S.VrrScreens.Add(saved);
            App.Current2.SaveSettings();
            Describe();
            var err = await Task.Run(() => NvVrr.Write(s.Gdi, saved));
            if (err != null) Osd.Show($"{s.Name}: {err}", Osd.Error, seconds: 5);
        }

        var on = Cards.Toggle(!saved.VrrOff, v => { saved.VrrOff = !v; Changed(); });
        on.ToolTip = "Variable refresh on this screen";
        System.Windows.Automation.AutomationProperties.SetName(on, $"Variable refresh on {s.Name}");

        var body = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var twice = new CheckBox { Content = "Show frames twice when the game is too slow for the screen (LFC)", IsChecked = !saved.NoDoubling };
        twice.Click += (_, _) => { saved.NoDoubling = twice.IsChecked != true; Changed(); };
        body.Children.Add(twice);

        if (s.MinHz > 0)
        {
            var mins = new List<(string, int)> { ($"The monitor's own ({s.MinHz} Hz)", 0) };
            mins.AddRange(new[] { 48, 55, 60, 65, 70, 80, 90, 100 }.Where(m => m > s.MinHz && m * 2 <= s.Hz).Select(m => ($"{m} Hz", m)));
            if (mins.All(m => m.Item2 != saved.MinHz)) mins.Add(($"{saved.MinHz} Hz", saved.MinHz));
            if (mins.Count > 1)
            {
                var row = Cards.Row(new TextBlock { Text = "Never refresh slower than", VerticalAlignment = VerticalAlignment.Center }, Cards.Combo(mins, saved.MinHz, m => { saved.MinHz = m; Changed(); }, 250));
                ((TextBlock)row.Children[0]).SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                row.Margin = new Thickness(0, 8, 0, 0);
                body.Children.Add(row);
                body.Children.Add(Cards.Desc("Raise it if an OLED or VA screen flickers in slow or uneven scenes: brightness steps show most at low refresh rates.", 6));
            }
        }
        var card = Cards.Card(Osd.Display, s.Name, "", on, body, d => desc = d);
        Describe();
        return card;
    }

    // ------------------------------------------------------------ NVIDIA's global settings

    void BuildGlobal(Dictionary<uint, uint> now, List<Screen> screens)
    {
        _global.Children.Clear();
        if (!NvApi.Available) return;
        _global.Children.Add(Cards.Header("NVIDIA, all games"));

        async void Write(Dictionary<uint, uint?> values, string done)
        {
            var err = await Task.Run(() => NvDriverSettings.Write(values));
            Osd.Show(err ?? done, err != null ? Osd.Error : Osd.Check, seconds: err != null ? 5 : 2.5);
            _ = Load();
        }

        int mode = !now.TryGetValue(NvDriverSettings.GsyncFeature, out uint feature) ? -1 : feature == 0 ? 0 : (int)now.GetValueOrDefault(NvDriverSettings.GsyncRequest, 1u);
        _global.Children.Add(Cards.Card("", "G-SYNC",
            "The same setting as in the NVIDIA Control Panel. \"Fullscreen only\" is the safer choice on OLED: in windows, ordinary apps can make the whole screen flicker.",
            Cards.Combo(new[] { ("Driver default", -1), ("Off", 0), ("Fullscreen only", 1), ("Fullscreen and windowed", 2) }, mode,
                m => Write(NvDriverSettings.ForGsync(m < 0 ? null : (GsyncMode)m), "G-SYNC changed. Restart running games"), 220)));

        uint vsync = now.GetValueOrDefault(NvDriverSettings.VSync, NvDriverSettings.VSyncApp);
        var syncs = new List<(string, uint)> { ("Game decides (default)", NvDriverSettings.VSyncApp), ("On", NvDriverSettings.VSyncOn), ("Off", NvDriverSettings.VSyncOff) };
        if (syncs.All(v => v.Item2 != vsync)) syncs.Add(("Set in the NVIDIA app", vsync));
        _global.Children.Add(Cards.Card("", "V-Sync",
            "With G-SYNC, \"On\" here and off inside the game removes the last bit of tearing near the top of the range without the usual delay.",
            Cards.Combo(syncs, vsync, v => Write(new() { [NvDriverSettings.VSync] = v == NvDriverSettings.VSyncApp ? null : v }, "V-Sync changed. Restart running games"), 220)));

        uint cap = now.GetValueOrDefault(NvDriverSettings.MaxFps);
        double fastest = screens.Where(s => s.Nvidia).Select(s => s.Hz).DefaultIfEmpty(0).Max();
        uint best = fastest >= 50 ? (uint)NvDriverSettings.CapFor(fastest) : 0;
        var caps = new List<(string, uint)> { ("No limit", 0u) };
        if (best > 0) caps.Add(($"{best} FPS (best for {fastest:0} Hz)", best));
        foreach (uint c in new uint[] { 60, 90, 116, 138, 157, 224 }) if (caps.All(x => x.Item2 != c)) caps.Add(($"{c} FPS", c));
        if (caps.All(x => x.Item2 != cap)) caps.Add(($"{cap} FPS", cap));
        _global.Children.Add(Cards.Card("", "Highest frame rate",
            "Keeps games just below the screen's top refresh rate, so they stay in the variable range instead of running into V-Sync.",
            Cards.Combo(caps, cap, c => Write(new() { [NvDriverSettings.MaxFps] = c == 0 ? null : c }, c == 0 ? "No frame rate limit" : $"Games stay at {c} FPS or below"), 220)));

        if (best > 0)
            _global.Children.Add(Cards.Card("", "Recommended for G-SYNC",
                $"Sets all three: G-SYNC for fullscreen games, V-Sync on, and at most {best} FPS for your fastest screen ({fastest:0} Hz). Then turn V-Sync off inside the games.",
                Cards.Button("Use these", () =>
                {
                    var v = NvDriverSettings.ForGsync(GsyncMode.Fullscreen);
                    v[NvDriverSettings.VSync] = NvDriverSettings.VSyncOn;
                    v[NvDriverSettings.MaxFps] = best;
                    Write(v, "Recommended G-SYNC settings are on. Restart running games");
                }, minWidth: 90)));
    }

    // ------------------------------------------------------------ hidden driver values

    void BuildHidden(Dictionary<string, uint> now, HashSet<string> known)
    {
        _hidden.Children.Clear();
        _hidden.Children.Add(Cards.Header("Hidden NVIDIA driver settings"));
        if (!NvApi.Available || known.Count == 0)
        {
            _hidden.Children.Add(Cards.Card("", NvApi.Available ? "Not in this driver" : "Only for NVIDIA cards",
                NvApi.Available ? "The installed driver doesn't contain the settings ScreenShift knows." : "These fine-tune how NVIDIA's driver handles variable refresh. There is nothing like it for AMD or Intel."));
            return;
        }
        foreach (var name in _pending.Keys.Where(k => !known.Contains(k)).ToList()) _pending.Remove(name);

        _applyNow = Cards.Button("Apply and restart driver", () => _ = ApplyHidden(restart: true), accent: true);
        _applyLater = Cards.Button("Apply at next PC restart", () => _ = ApplyHidden(restart: false));
        _undoAll = Cards.Button("Undo all", () => _ = UndoAll());
        _undoAll.ToolTip = "Puts every value back to what it was before ScreenShift changed it";
        _hidden.Children.Add(Cards.Card("", "Read this first",
            "NVIDIA doesn't document or support these, and the driver only reads them when it starts. Restarting the driver turns the screens black for a few seconds and closes or crashes running games, so quit them first. " +
            "Windows asks for admin rights. Installing a new driver can reset them.",
            below: new Border { Margin = new Thickness(0, 10, 0, 0), Child = Cards.Row(_applyNow, _applyLater, _undoAll) }, descRef: null));
        _pendingText = Cards.Desc("", 8);
        _pendingText.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        ((StackPanel)((Grid)((Border)_hidden.Children[^1]).Child).Children[1]).Children.Add(_pendingText);

        foreach (var group in NvTweaks.All.Where(t => known.Contains(t.Name)).GroupBy(t => t.Group))
        {
            var rows = new StackPanel { Margin = new Thickness(0, 12, 0, 4) };
            foreach (var t in group) rows.Children.Add(TweakRow(t, now));
            _hidden.Children.Add(new Expander { Header = group.Key, Content = rows, Margin = new Thickness(0, 0, 0, 4), IsExpanded = group.Any(t => t.Name == NvTweaks.FrameSplit) });
        }
        RefreshPending();
    }

    UIElement TweakRow(NvTweak t, Dictionary<string, uint> now)
    {
        uint current = now.GetValueOrDefault(t.Name, t.Default);
        var choices = t.Choices.Select(c => (c.Label, c.Value)).ToList();
        if (choices.All(c => c.Value != current)) choices.Add(($"Set elsewhere ({current})", current));
        var box = Cards.Combo(choices, _pending.GetValueOrDefault(t.Name, current), v =>
        {
            if (v == current) _pending.Remove(t.Name); else _pending[t.Name] = v;
            RefreshPending();
        }, 230);
        System.Windows.Automation.AutomationProperties.SetName(box, t.Title);

        var row = new Grid { Margin = new Thickness(0, 0, 0, 14), ToolTip = t.Name };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Cards.Row(Cards.Title(t.Title));
        if (current != t.Default) title.Children.Add(Cards.Badge("Changed"));
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(title);
        text.Children.Add(Cards.Desc(t.Desc));
        row.Children.Add(text);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        return row;
    }

    void RefreshPending()
    {
        if (_pendingText == null) return;
        _applyNow!.IsEnabled = _applyLater!.IsEnabled = _pending.Count > 0;
        _undoAll!.IsEnabled = S.NvTweaksBefore.Count > 0;
        _pendingText.Text = _pending.Count switch { 0 => "", 1 => "1 change not applied yet", int n => $"{n} changes not applied yet" };
        _pendingText.Visibility = _pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    bool ConfirmRestart() => MessageBox.Show(_host,
        "All screens go black for a few seconds while the NVIDIA driver restarts. Running games and video apps can close or crash.\n\nSave your work and quit games first. Restart the driver now?",
        "Restart the graphics driver", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    async Task ApplyHidden(bool restart)
    {
        if (_pending.Count == 0 || (restart && !ConfirmRestart())) return;
        var now = NvTweaks.Read();
        var before = new Dictionary<string, uint?>(S.NvTweaksBefore);
        foreach (var name in _pending.Keys) before.TryAdd(name, now.TryGetValue(name, out uint v) ? v : null);
        await Run(_pending.ToDictionary(p => p.Key, p => (uint?)p.Value), restart, () => { S.NvTweaksBefore = before; _pending.Clear(); });
    }

    async Task UndoAll()
    {
        if (S.NvTweaksBefore.Count == 0) return;
        var answer = MessageBox.Show(_host, "Put all hidden driver settings back to what they were before ScreenShift changed them.\n\nYes: restart the driver now (screens go black for a few seconds, quit games first)\nNo: at the next PC restart",
            "Undo driver settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return;
        // A value set by another tool before that isn't one of the offered choices can't be written back: use NVIDIA's default then.
        var back = S.NvTweaksBefore.Where(b => NvTweaks.All.Any(t => t.Name == b.Key))
            .ToDictionary(b => b.Key, b => b.Value is uint v && NvTweaks.Parse($"{b.Key}={v}") != null ? b.Value : null);
        await Run(back, answer == MessageBoxResult.Yes, () => { S.NvTweaksBefore = []; _pending.Clear(); });
    }

    async Task Run(Dictionary<string, uint?> changes, bool restart, Action saved)
    {
        _applyNow!.IsEnabled = _applyLater!.IsEnabled = _undoAll!.IsEnabled = false;
        var (ok, message) = await NvTweaks.Apply(changes, restart);
        if (ok) { saved(); App.Current2.SaveSettings(); }
        Osd.Show(message, ok ? Osd.Check : Osd.Error, seconds: 5);
        await Load();
    }
}
