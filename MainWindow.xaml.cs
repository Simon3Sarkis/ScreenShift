using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenShift.Core;
using ScreenShift.UI;

namespace ScreenShift;

public partial class MainWindow : Window
{
    static AppSettings S => App.Settings;
    readonly Dictionary<int, HotkeyBox> _boxes = [];
    bool _loading = true;

    // Navigation order (left column)
    public const int NavProfiles = 0, NavLayout = 1, NavGames = 2, NavHdr = 3, NavVrr = 4, NavMonitors = 5, NavCursor = 6, NavOled = 7, NavSettings = 8;
    readonly FrameworkElement[] _pages;
    readonly LayoutPage _layoutPage;
    readonly GamesPage _gamesPage;
    readonly MonitorsPage _monitorsPage;

    public MainWindow()
    {
        InitializeComponent();

        BridgeToggle.IsChecked = S.CursorBridge;
        ModeBox.SelectedIndex = (int)S.BridgeMode;
        ConfirmToggle.IsChecked = S.ConfirmAfterSwitch;
        ConfirmSecs.SelectedIndex = S.ConfirmSeconds <= 8 ? 0 : S.ConfirmSeconds <= 15 ? 1 : 2;
        OsdToggle.IsChecked = S.ShowOsd;
        TrayToggle.IsChecked = S.StartMinimized;
        ThemeBox.SelectedIndex = S.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        StartupToggle.IsChecked = App.StartWithWindows;
        AutoUpdateToggle.IsChecked = S.AutoCheckUpdates;
        AboutText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)} · Settings and log: %APPDATA%\\ScreenShift";

        SetupKey(CycleKey, App.HkCycle, () => S.CycleHotkey, k => S.CycleHotkey = k);
        SetupKey(EmergencyKey, App.HkEmergency, () => S.EmergencyHotkey, k => S.EmergencyHotkey = k);
        SetupKey(BridgeKey, App.HkBridge, () => S.BridgeToggleHotkey, k => S.BridgeToggleHotkey = k);
        SetupKey(BlackoutKey, App.HkBlackout, () => S.BlackoutHotkey, k => S.BlackoutHotkey = k);
        SetupKey(IdleKey, App.HkIdleBlackout, () => S.IdleBlackoutToggleHotkey, k => S.IdleBlackoutToggleHotkey = k);
        SetupKey(TaskbarKey, App.HkTaskbar, () => S.TaskbarToggleHotkey, k => S.TaskbarToggleHotkey = k);
        _layoutPage = new LayoutPage(this) { Visibility = Visibility.Collapsed };
        _gamesPage = new GamesPage(this) { Visibility = Visibility.Collapsed };
        _monitorsPage = new MonitorsPage(this) { Visibility = Visibility.Collapsed };
        Pages.Children.Add(_layoutPage);
        Pages.Children.Add(_gamesPage);
        Pages.Children.Add(_monitorsPage);
        var hdrPage = new HdrPage(this) { Visibility = Visibility.Collapsed };
        var vrrPage = new VrrPage(this) { Visibility = Visibility.Collapsed };
        Pages.Children.Add(hdrPage);
        Pages.Children.Add(vrrPage);
        _pages = [PageProfiles, _layoutPage, _gamesPage, hdrPage, vrrPage, _monitorsPage, PageCursor, PageOled, PageSettings];
        BuildOledExtras();
        SwitchingExtras.Children.Add(Cards.Card("\uE7F4", "Switch profiles when screens are plugged in",
            "When a screen is connected or switched on and exactly the screens of a profile are there, that profile is applied. Turn it on per profile in its \u22EF menu.",
            Cards.Toggle(S.AutoSwitchOnConnect, on => { S.AutoSwitchOnConnect = on; App.Current2.SaveSettings(); })));
        SwitchingExtras.Children.Add(Cards.Card("\uE8C8", "Back up profiles",
            "Saves your profiles and games to a file, to keep safe or bring to another PC. Restoring adds them next to the ones you have.",
            Cards.Row(Cards.Button("Restore…", ImportProfiles), Cards.Button("Back up…", ExportProfiles))));
        SwitchingExtras.Children.Add(Cards.Card("\uE756", "Stream Deck, Steam and scripts",
            "Run ScreenShift.exe with a command, e.g. --apply \"LG OLED only\", --hdr on|off|toggle, --game-hdr, --brightness 40, --taskbar, --screensaver, --blackout, --screens-off, --cycle. The running app does it at once.",
            Cards.Button("Copy example", () =>
            {
                var exe = Environment.ProcessPath ?? "ScreenShift.exe";
                var name = S.Profiles.FirstOrDefault()?.Name ?? "Profile name";
                Clipboard.SetText($"\"{exe}\" --apply \"{name}\"");
                Osd.Show("Copied the command", Osd.Check);
            })));

        LoadOled();
        UpdateModeDesc();

        // The window lives for the whole session (hidden when closed), so these subscriptions never leak.
        App.Current2.ProfilesChanged += OnProfilesChanged;
        App.Current2.DisplaysChanged += OnDisplaysChanged;
        App.Current2.UpdateChanged += RefreshUpdateUI;
        App.Current2.OledChanged += () => { _loading = true; LoadOled(); _loading = false; };
        Diagram.SizeChanged += (_, _) => DrawDiagram();

        RefreshAll();
        RefreshUpdateUI();
        _loading = false;
    }

    bool _dirty;

    void OnProfilesChanged() { if (IsVisible) BuildProfiles(); else _dirty = true; }
    void OnDisplaysChanged() { if (IsVisible) { BridgeToggle.IsChecked = S.CursorBridge; RefreshCurrent(); DrawDiagram(); } else _dirty = true; }

    /// <summary>Called before the hidden window is shown again.</summary>
    public void Reload()
    {
        _loading = true;
        BridgeToggle.IsChecked = S.CursorBridge;
        StartupToggle.IsChecked = App.StartWithWindows;
        LoadOled();
        _loading = false;
        RefreshUpdateUI();
        if (_dirty) { _dirty = false; RefreshAll(); }
        else RefreshCurrent();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!App.IsExiting && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;   // keep running in the tray
            Hide();
        }
        base.OnClosing(e);
    }

    void RefreshAll()
    {
        RefreshCurrent();
        BuildProfiles();
        DrawDiagram();
    }

    // ================================================================ profiles page

    void RefreshCurrent()
    {
        try
        {
            var snap = DisplayProfiles.CaptureSnapshot();
            var live = Monitors.Enumerate();
            CurrentSummary.Text = string.Join("   ·   ", snap.Monitors.OrderBy(m => m.X).Select(m =>
            {
                var lm = live.FirstOrDefault(l => l.Bounds.Left == m.X && l.Bounds.Top == m.Y);
                var scale = lm != null ? $" · {Math.Round(lm.Scale * 100)}%" : "";
                return $"{m.Name} {m.Width}×{m.Height} @ {m.RefreshHz:0.#} Hz{scale}{(m.HdrEnabled ? " · HDR" : "")}";
            }));
            if (string.IsNullOrWhiteSpace(NewName.Text)) NewName.Text = SuggestName(snap.Monitors);
        }
        catch (Exception ex) { CurrentSummary.Text = "Could not read the display layout: " + ex.Message; }
    }

    static string SuggestName(List<MonitorRef> mons)
    {
        var name = mons.Count == 1 ? mons[0].Name + " only" : string.Join(" + ", mons.OrderBy(m => m.X).Select(m => m.Name));
        if (name.Length > 40) name = $"{mons.Count} displays";
        var baseName = name; int n = 2;
        while (S.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{baseName} ({n++})";
        return name;
    }

    void BuildProfiles()
    {
        // Drop old profile hotkey boxes
        foreach (var id in _boxes.Keys.Where(k => k >= App.HkProfileBase).ToList()) _boxes.Remove(id);
        ProfileList.Children.Clear();
        EmptyState.Visibility = S.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < S.Profiles.Count; i++) ProfileList.Children.Add(MakeCard(S.Profiles[i], i));
        MarkConflicts();
    }

    UIElement MakeCard(Profile p, int index)
    {
        bool active = p.Id == S.LastProfileId;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(LayoutPicture(p, active));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        var title = new TextBlock { Text = p.Name, Style = (Style)FindResource("CardTitle") };
        titleRow.Children.Add(title);
        if (active)
        {
            var badge = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            var bt = new TextBlock { Text = "Active", FontSize = 11 };
            bt.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            badge.Child = bt;
            titleRow.Children.Add(badge);
        }
        text.Children.Add(titleRow);
        text.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("CardDesc"),
            Text = string.Join("   ·   ", p.Monitors.OrderBy(m => m.X).Select(m =>
                $"{m.Name} {m.Width}×{m.Height} @ {m.RefreshHz:0.#} Hz{(m.HdrEnabled ? " · HDR" : "")}{(m.Primary ? " · main" : "")}"))
        });
        var extras = new List<string>();
        if (p.Colors.Any(c => !c.IsDefault)) extras.Add("color output saved");
        if (p.AudioDeviceName != null) extras.Add($"sound: {p.AudioDeviceName}");
        if (p.TaskbarAutoHide is bool th) extras.Add(th ? "taskbar hidden" : "taskbar shown");
        if (!string.IsNullOrWhiteSpace(p.HdrPreset)) extras.Add($"HDR: {p.HdrPreset}");
        if (p.SdrWhiteNits is int sw) extras.Add($"SDR white: {sw} nits");
        if (p.MonitorInputs is { Count: > 0 }) extras.Add($"{p.MonitorInputs.Count} input switch{(p.MonitorInputs.Count > 1 ? "es" : "")}");
        if (p.AutoApplyWhenConnected) extras.Add("applies when its screens are plugged in");
        if (extras.Count > 0)
        {
            var ex = new TextBlock { Style = (Style)FindResource("CardDesc"), Text = string.Join("   ·   ", extras) };
            ex.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            text.Children.Add(ex);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var key = new HotkeyBox { Margin = new Thickness(0, 0, 8, 0), Width = 170 };
        SetupKey(key, App.HkProfileBase + index, () => p.Hotkey, k => p.Hotkey = k);
        Grid.SetColumn(key, 2);
        grid.Children.Add(key);

        var apply = new Button { Content = "Apply", MinWidth = 80, Height = 32, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        apply.Click += (_, _) => _ = App.Current2.ApplyProfile(p);
        Grid.SetColumn(apply, 3);
        grid.Children.Add(apply);

        var more = new Button { Content = "", Style = (Style)FindResource("IconButton"), ToolTip = "More options" };
        System.Windows.Automation.AutomationProperties.SetName(more, "More options");
        more.Click +=(_, _) => { var m = BuildMenu(p, index, title, text); m.PlacementTarget = more; m.IsOpen = true; };
        Grid.SetColumn(more, 4);
        grid.Children.Add(more);

        return new Border { Style = (Style)FindResource("Card"), Child = grid };
    }

    /// <summary>A small drawing of the profile's screens as they're arranged; the main display is filled with the accent color.</summary>
    FrameworkElement LayoutPicture(Profile p, bool active)
    {
        const double W = 64, H = 40;
        var canvas = new Canvas { Width = W, Height = H };
        var mons = p.Monitors.Where(m => m.Width > 0 && m.Height > 0).ToList();
        if (mons.Count > 0)
        {
            int minX = mons.Min(m => m.X), minY = mons.Min(m => m.Y);
            int maxX = mons.Max(m => m.X + m.Width), maxY = mons.Max(m => m.Y + m.Height);
            double k = Math.Min(W / Math.Max(1, maxX - minX), H / Math.Max(1, maxY - minY));
            double ox = (W - (maxX - minX) * k) / 2, oy = (H - (maxY - minY) * k) / 2;
            foreach (var m in mons)
            {
                var r = new Border
                {
                    Width = Math.Max(4, m.Width * k - 2), Height = Math.Max(4, m.Height * k - 2),
                    CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1),
                    ToolTip = $"{m.Name} {m.Width}×{m.Height}{(m.Primary ? " (main)" : "")}",
                };
                r.SetResourceReference(Border.BorderBrushProperty, active ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush");
                r.SetResourceReference(Border.BackgroundProperty, m.Primary ? (active ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDisabledBrush") : "ControlFillColorDefaultBrush");
                Canvas.SetLeft(r, ox + (m.X - minX) * k + 1);
                Canvas.SetTop(r, oy + (m.Y - minY) * k + 1);
                canvas.Children.Add(r);
            }
        }
        return new Border { Child = canvas, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    }

    void ExportProfiles()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "ScreenShift profiles.json", Filter = "ScreenShift backup (*.json)|*.json", DefaultExt = ".json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var backup = new ProfileBackup { Profiles = S.Profiles, Games = S.Games };
            System.IO.File.WriteAllBytes(dlg.FileName, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(backup, SettingsJson.Default.ProfileBackup));
            Osd.Show($"Saved {S.Profiles.Count} profiles", Osd.Check);
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't save the backup: " + ex.Message, "ScreenShift"); }
    }

    void ImportProfiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "ScreenShift backup (*.json)|*.json|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        ProfileBackup? backup;
        try { backup = System.Text.Json.JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(dlg.FileName), SettingsJson.Default.ProfileBackup); }
        catch (Exception ex) { MessageBox.Show(this, "That file isn't a ScreenShift backup: " + ex.Message, "ScreenShift"); return; }
        if (backup == null || backup.Profiles.Count == 0 && backup.Games.Count == 0) { MessageBox.Show(this, "That backup has no profiles in it.", "ScreenShift"); return; }

        int added = 0, games = 0;
        var keys = App.Current2.UsedHotkeys();
        foreach (var p in backup.Profiles)
        {
            p.Id = Guid.NewGuid().ToString("N");   // never clash with a profile that's already here
            var name = p.Name; int n = 2;
            while (S.Profiles.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{p.Name} ({n++})";
            p.Name = name;
            if (p.Hotkey != null && keys.Any(k => k.SameAs(p.Hotkey))) p.Hotkey = null;   // keep the shortcuts you already use
            if (p.Hotkey != null) keys.Add(p.Hotkey);
            p.Colors ??= [];
            S.Profiles.Add(p);
            added++;
        }
        foreach (var g in backup.Games)
            if (S.Games.All(x => !x.Exe.Equals(g.Exe, StringComparison.OrdinalIgnoreCase)))
            {
                if (g.ProfileId != null && backup.Profiles.All(x => x.Id != g.ProfileId)) g.ProfileId = null;
                S.Games.Add(g); games++;
            }
        App.Current2.NotifyProfilesChanged();
        App.Current2.NotifyGamesChanged();
        Osd.Show($"Added {added} profiles{(games > 0 ? $" and {games} games" : "")}", Osd.Check);
    }

    ContextMenu BuildMenu(Profile p, int index, TextBlock title, StackPanel host)
    {
        // The "⋯" button draws its dots with the icon font, and a ContextMenu inherits fonts from the
        // button it opens from. Without this, every letter in the menu rendered as an icon (gibberish).
        var menu = new ContextMenu { FontFamily = FontFamily, FontSize = 14 };
        MenuItem Item(string header, string glyph, Action a, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, Icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont") } };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
            return mi;
        }

        Item("Rename", "", () => BeginRename(p, title, host));
        Item("Update with current layout", "", () =>
        {
            App.Current2.UpdateProfileFromCurrent(p);
            Osd.Show($"\"{p.Name}\" updated", Osd.Check);
        });
        var hdr = Item("Restore HDR on/off", "", () => { p.RestoreHdr = !p.RestoreHdr; App.Current2.SaveSettings(); });
        hdr.IsCheckable = true; hdr.IsChecked = p.RestoreHdr;
        var auto = Item("Apply when its screens are plugged in", "\uE7F4", () => { p.AutoApplyWhenConnected = !p.AutoApplyWhenConnected; App.Current2.NotifyProfilesChanged(); });
        auto.IsCheckable = true; auto.IsChecked = p.AutoApplyWhenConnected;

        // Sound output with this profile
        var sound = new MenuItem { Header = "Sound output", Icon = new TextBlock { Text = Osd.Audio, FontFamily = (FontFamily)FindResource("IconFont") } };
        void SoundItem(string header, string? id, string? name)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = p.AudioDeviceId == id };
            mi.Click += (_, _) => { p.AudioDeviceId = id; p.AudioDeviceName = name; App.Current2.NotifyProfilesChanged(); };
            sound.Items.Add(mi);
        }
        SoundItem("Don't change", null, null);
        var outputs = AudioDevices.Outputs();
        foreach (var d in outputs) SoundItem(d.Name, d.Id, d.Name);
        if (p.AudioDeviceId != null && outputs.All(d => d.Id != p.AudioDeviceId))
            SoundItem($"{p.AudioDeviceName} (not connected)", p.AudioDeviceId, p.AudioDeviceName);
        menu.Items.Add(sound);

        // Taskbar with this profile
        var tb = new MenuItem { Header = "Taskbar", Icon = new TextBlock { Text = Osd.Taskbar, FontFamily = (FontFamily)FindResource("IconFont") } };
        foreach (var (label, val) in new[] { ("Don't change", (bool?)null), ("Always shown", false), ("Hide automatically", true) })
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = p.TaskbarAutoHide == val };
            mi.Click += (_, _) => { p.TaskbarAutoHide = val; App.Current2.NotifyProfilesChanged(); };
            tb.Items.Add(mi);
        }
        menu.Items.Add(tb);

        // HDR preset with this profile
        var hp = new MenuItem { Header = "HDR preset", Icon = new TextBlock { Text = Osd.Hdr, FontFamily = (FontFamily)FindResource("IconFont") } };
        void HdrPresetItem(string label, string? val)
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = p.HdrPreset == val };
            mi.Click += (_, _) => { p.HdrPreset = val; App.Current2.NotifyProfilesChanged(); };
            hp.Items.Add(mi);
        }
        HdrPresetItem("Don't change", null);
        foreach (var pr in Core.HdrTuning.HdrPresets.BuiltIn.Concat(S.HdrPresets)) HdrPresetItem(pr.Name, pr.Name);
        menu.Items.Add(hp);

        // SDR white brightness with this profile
        var swMenu = new MenuItem { Header = "SDR white (HDR desktop)", Icon = new TextBlock { Text = Osd.Brightness, FontFamily = (FontFamily)FindResource("IconFont") } };
        foreach (var (label, val) in new[] { ("Don't change", (int?)null), ("100 nits (dark room)", 100), ("140 nits", 140), ("200 nits (office)", 200), ("280 nits (bright room)", 280) })
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = p.SdrWhiteNits == val };
            mi.Click += (_, _) => { p.SdrWhiteNits = val; App.Current2.NotifyProfilesChanged(); };
            swMenu.Items.Add(mi);
        }
        menu.Items.Add(swMenu);

        // Monitor DDC/CI input switching with this profile
        var ddcWithInputs = Ddc.Cached.Where(m => m.Inputs.Count > 0).ToList();
        if (ddcWithInputs.Count > 0)
        {
            var inp = new MenuItem { Header = "Monitor input (DDC/CI)", Icon = new TextBlock { Text = Osd.Display, FontFamily = (FontFamily)FindResource("IconFont") } };
            foreach (var dm in ddcWithInputs)
            {
                var sub = new MenuItem { Header = dm.Name };
                p.MonitorInputs.TryGetValue(dm.DevicePath, out int curCode);
                bool hasCode = p.MonitorInputs.ContainsKey(dm.DevicePath);
                var none = new MenuItem { Header = "Don't change", IsCheckable = true, IsChecked = !hasCode };
                none.Click += (_, _) => { p.MonitorInputs.Remove(dm.DevicePath); App.Current2.NotifyProfilesChanged(); };
                sub.Items.Add(none);
                foreach (var code in dm.Inputs)
                {
                    var mi = new MenuItem { Header = Ddc.InputName(code), IsCheckable = true, IsChecked = hasCode && curCode == code };
                    mi.Click += (_, _) => { p.MonitorInputs[dm.DevicePath] = code; App.Current2.NotifyProfilesChanged(); };
                    sub.Items.Add(mi);
                }
                inp.Items.Add(sub);
            }
            menu.Items.Add(inp);
        }
        menu.Items.Add(new Separator());
        Item("Move up", "", () => Move(index, -1), index > 0);
        Item("Move down", "", () => Move(index, 1), index < S.Profiles.Count - 1);
        menu.Items.Add(new Separator());
        Item("Delete", "", () =>
        {
            if (MessageBox.Show(this, $"Delete the profile \"{p.Name}\"?", "ScreenShift", MessageBoxButton.YesNo, MessageBoxImage.None, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            S.Profiles.Remove(p);
            App.Current2.NotifyProfilesChanged();
        });
        return menu;
    }

    void Move(int index, int delta)
    {
        var list = S.Profiles;
        int j = index + delta;
        if (j < 0 || j >= list.Count) return;
        (list[index], list[j]) = (list[j], list[index]);
        App.Current2.NotifyProfilesChanged();
    }

    void BeginRename(Profile p, TextBlock title, StackPanel host)
    {
        var row = (StackPanel)host.Children[0];
        var box = new TextBox { Text = p.Name, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        host.Children.RemoveAt(0);
        host.Children.Insert(0, box);
        bool done = false;
        void Commit(bool save)
        {
            if (done) return;
            done = true;
            var name = box.Text.Trim();
            if (save && name.Length > 0 && name != p.Name) { p.Name = name; App.Current2.NotifyProfilesChanged(); }
            else { host.Children.RemoveAt(0); host.Children.Insert(0, row); }
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(true); else if (e.Key == Key.Escape) Commit(false); };
        box.LostKeyboardFocus += (_, _) => Commit(true);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    void SaveNew_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = NewName.Text.Trim();
            if (name.Length == 0) name = SuggestName(DisplayProfiles.CaptureSnapshot().Monitors);
            var p = App.Current2.SaveCurrentAsProfile(name);
            NewName.Text = "";
            RefreshCurrent();
            Osd.Show($"Saved \"{p.Name}\"", Osd.Check);
        }
        catch (Exception ex)
        {
            Log.Write("Save profile failed: " + ex);
            Osd.Show("Could not save: " + ex.Message, Osd.Error, seconds: 5);
        }
    }

    void NewName_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SaveNew_Click(sender, e); }

    void Arrange_Click(object sender, RoutedEventArgs e) => SelectPage(NavLayout);

    // ================================================================ hotkeys

    public void SetupKey(HotkeyBox box, int id, Func<Hotkey?> get, Action<Hotkey?> set)
    {
        box.Hotkey = get();
        _boxes[id] = box;
        box.HotkeyChanged += (b, hk) =>
        {
            if (hk != null && FindOwner(hk, id) is { } owner)
            {
                Osd.Show($"{hk} is already used for {owner}", Osd.Error, seconds: 3);
                b.Hotkey = get();
                return;
            }
            set(hk);
            App.Current2.SaveSettings();
            App.Current2.RegisterHotkeys();
            MarkConflicts();
            if (id >= App.HkProfileBase || id == App.HkCycle) App.Current2.NotifyProfilesChanged();
        };
    }

    static string? FindOwner(Hotkey hk, int exceptId)
    {
        if (exceptId != App.HkCycle && hk.SameAs(S.CycleHotkey)) return "cycling profiles";
        if (exceptId != App.HkEmergency && hk.SameAs(S.EmergencyHotkey)) return "the emergency action";
        if (exceptId != App.HkBridge && hk.SameAs(S.BridgeToggleHotkey)) return "cursor alignment";
        if (exceptId != App.HkBlackout && hk.SameAs(S.BlackoutHotkey)) return "black out now";
        if (exceptId != App.HkIdleBlackout && hk.SameAs(S.IdleBlackoutToggleHotkey)) return "idle black-out";
        if (exceptId != App.HkTaskbar && hk.SameAs(S.TaskbarToggleHotkey)) return "the taskbar";
        if (exceptId != App.HkHdr && hk.SameAs(S.HdrHotkey)) return "HDR on/off";
        if (exceptId != App.HkGameHdr && hk.SameAs(S.GameHdrHotkey)) return "game HDR";
        for (int i = 0; i < S.Profiles.Count; i++)
            if (exceptId != App.HkProfileBase + i && hk.SameAs(S.Profiles[i].Hotkey)) return $"\"{S.Profiles[i].Name}\"";
        return null;
    }

    void MarkConflicts()
    {
        if (DevSnap.Active) return;   // the installed copy holds the same keys while pictures are taken
        var failed = Core.Engine.FailedHotkeys;
        foreach (var (id, box) in _boxes) box.Conflict = failed.Contains(id) && box.Hotkey != null;
    }

    // ================================================================ cursor page

    void BridgeToggle_Click(object sender, RoutedEventArgs e) => App.Current2.SetBridge(BridgeToggle.IsChecked == true);

    void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateModeDesc();
        if (_loading || ModeBox.SelectedIndex < 0) return;
        S.BridgeMode = (BridgeMode)ModeBox.SelectedIndex;
        Core.Engine.SetBridge(S.CursorBridge, S.BridgeMode);
        App.Current2.SaveSettings();
    }

    void UpdateModeDesc()
    {
        if (ModeDesc == null) return;
        ModeDesc.Text = ModeBox.SelectedIndex <= 0
            ? "The whole edge of one screen maps onto the whole edge of the next: top to top, middle to middle, bottom to bottom. No dead zones. Best for screens of the same physical size, like a 27\" 4K at 150% next to a 27\" 1440p at 100%."
            : "Moves the same real distance using each screen's scaling. Best when the screens are different physical sizes. Parts of a longer edge land in the nearest corner.";
    }

    void DrawDiagram()
    {
        Diagram.Children.Clear();
        List<LiveMonitor> mons;
        try { mons = Monitors.Enumerate(withNames: true); } catch { return; }
        if (mons.Count == 0 || Diagram.ActualWidth < 50) return;

        int minX = mons.Min(m => m.Bounds.Left), minY = mons.Min(m => m.Bounds.Top);
        int maxX = mons.Max(m => m.Bounds.Right), maxY = mons.Max(m => m.Bounds.Bottom);
        double w = Diagram.ActualWidth, h = Diagram.ActualHeight;
        double k = Math.Min((w - 8) / (maxX - minX), (h - 8) / (maxY - minY));
        double ox = (w - (maxX - minX) * k) / 2, oy = (h - (maxY - minY) * k) / 2;

        foreach (var m in mons)
        {
            var b = new Border
            {
                Width = Math.Max(10, m.Bounds.Width * k - 6), Height = Math.Max(10, m.Bounds.Height * k - 6),
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(m.Primary ? 2 : 1),
            };
            b.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            b.SetResourceReference(Border.BorderBrushProperty, m.Primary ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush");
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(6) };
            sp.Children.Add(Txt(m.Name, 13, true));
            sp.Children.Add(Txt($"{m.Bounds.Width} × {m.Bounds.Height} at {Math.Round(m.Scale * 100)}%", 11, false));
            sp.Children.Add(Txt($"looks like {m.LogicalWidth} × {m.LogicalHeight}", 11, false, secondary: true));
            b.Child = new Viewbox { Child = sp, StretchDirection = StretchDirection.DownOnly };
            Canvas.SetLeft(b, ox + (m.Bounds.Left - minX) * k + 3);
            Canvas.SetTop(b, oy + (m.Bounds.Top - minY) * k + 3);
            Diagram.Children.Add(b);
        }

        var scales = mons.Select(m => Math.Round(m.Scale * 100)).Distinct().ToList();
        DiagramNote.Text = mons.Count < 2
            ? "Only one display is active, so there is nothing to align right now."
            : scales.Count > 1 || mons.Select(m => m.Bounds.Height).Distinct().Count() > 1
                ? "Windows lines these screens up in raw pixels, so without help the cursor sticks at part of the edge and lands at the wrong height. With alignment on, it lands at the matching spot on the next screen."
                : "These screens share the same scaling and size, so Windows already lines them up. Alignment stays ready for when you switch profiles.";
    }

    static TextBlock Txt(string s, double size, bool bold, bool secondary = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }

    // ================================================================ OLED care page

    void LoadOled()
    {
        IdleToggle.IsChecked = S.IdleBlackout;
        BusyToggle.IsChecked = S.BlackoutSkipWhenBusy;
        int idx = IdleMinutes.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => int.Parse((string)i.Tag) >= S.IdleBlackoutMinutes);
        IdleMinutes.SelectedIndex = idx < 0 ? IdleMinutes.Items.Count - 1 : idx;
        try { TaskbarToggle.IsChecked = Core.Taskbar.AutoHide; } catch { }
        BuildScreenChecks();
        LoadOledExtras();
    }

    void BuildScreenChecks()
    {
        ScreenChecks.Children.Clear();
        var screens = new List<(string Path, string Label)>();
        try
        {
            var ids = Monitors.Identify();
            foreach (var m in Monitors.Enumerate())
                if (ids.TryGetValue(m.GdiName, out var id) && !screens.Any(x => x.Path.Equals(id.DevicePath, StringComparison.OrdinalIgnoreCase)))
                    screens.Add((id.DevicePath, id.Name));
        }
        catch (Exception ex) { Log.Write("Screen list failed: " + ex.Message); }
        // Chosen screens that are currently off still show up, so switching profiles doesn't lose the choice.
        foreach (var path in S.BlackoutMonitors)
            if (!screens.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                var name = S.Profiles.SelectMany(p => p.Monitors).FirstOrDefault(m => m.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Name ?? "Screen";
                screens.Add((path, name + " (off right now)"));
            }
        foreach (var (path, label) in screens)
        {
            var cb = new CheckBox
            {
                Content = label, Margin = new Thickness(0, 0, 24, 0), Tag = path,
                IsChecked = S.BlackoutMonitors.Contains(path, StringComparer.OrdinalIgnoreCase),
            };
            cb.Click += (_, _) =>
            {
                S.BlackoutMonitors = ScreenChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                UpdateScreensDesc();
                App.Current2.ApplyBlackoutSettings();
                App.Current2.SaveSettings();
            };
            ScreenChecks.Children.Add(cb);
        }
        UpdateScreensDesc();
    }

    void UpdateScreensDesc() => ScreensDesc.Text = S.BlackoutMonitors.Count == 0
        ? "None ticked, so every screen is blacked out. Tick your OLED to protect only that one."
        : "Only the ticked screens are blacked out. Screens are recognised by their hardware ID, so this survives profile switches.";

    void Oled_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || IdleMinutes.SelectedItem is not ComboBoxItem item) return;
        bool wasOn = S.IdleBlackout;
        S.IdleBlackout = IdleToggle.IsChecked == true;
        S.IdleBlackoutMinutes = int.Parse((string)item.Tag);
        S.BlackoutSkipWhenBusy = BusyToggle.IsChecked == true;
        App.Current2.ApplyBlackoutSettings();
        App.Current2.SaveSettings();
        if (S.IdleBlackout != wasOn) Log.Write($"Idle black-out {(S.IdleBlackout ? "on" : "off")} ({S.IdleBlackoutMinutes} min)");
    }

    void TryBlackout_Click(object sender, RoutedEventArgs e) => Core.Engine.ToggleBlackout();

    void TaskbarToggle_Click(object sender, RoutedEventArgs e) => App.Current2.SetTaskbarAutoHide(TaskbarToggle.IsChecked == true);

    // ================================================================ settings page

    void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.ConfirmAfterSwitch = ConfirmToggle.IsChecked == true;
        S.ConfirmSeconds = int.Parse((string)((ComboBoxItem)ConfirmSecs.SelectedItem).Tag);
        S.ShowOsd = OsdToggle.IsChecked == true;
        S.AutoCheckUpdates = AutoUpdateToggle.IsChecked == true;
        S.StartMinimized = TrayToggle.IsChecked == true;
        var theme = (string)((ComboBoxItem)ThemeBox.SelectedItem).Tag;
        if (theme != S.Theme) { S.Theme = theme; App.Current2.ApplyTheme(); }
        App.Current2.SaveSettings();
    }

    void Startup_Click(object sender, RoutedEventArgs e)
    {
        try { App.StartWithWindows = StartupToggle.IsChecked == true; }
        catch (Exception ex) { Osd.Show("Could not change startup: " + ex.Message, Osd.Error); }
        StartupToggle.IsChecked = App.StartWithWindows;
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.Dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.Dir}\"") { UseShellExecute = true })?.Dispose();
    }

    void Exit_Click(object sender, RoutedEventArgs e) => App.Current2.ExitApp();

    // ================================================================ updates

    bool _updateBusy;

    public void SelectPage(int index) => Nav.SelectedIndex = index;

    void RefreshUpdateUI()
    {
        if (_updateBusy) return;
        var u = App.Current2.AvailableUpdate;
        var last = S.LastUpdateCheck is { } t ? $"Last checked {t:d MMM, HH:mm}." : "Not checked yet.";
        if (u != null)
        {
            UpdateTitle.Text = $"Version {u.Version} is available";
            UpdateText.Text = $"You have {Updater.Current}. Installing takes a few seconds: ScreenShift restarts by itself and keeps your profiles.";
            UpdateBtn.Content = "Install update";
            UpdateBtn.SetResourceReference(StyleProperty, "AccentButtonStyle");
            UpdateIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            NotesBtn.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateTitle.Text = "ScreenShift is up to date";
            UpdateText.Text = $"Version {Updater.Current}. {last}";
            UpdateBtn.Content = "Check for updates";
            UpdateBtn.ClearValue(StyleProperty);
            UpdateIcon.ClearValue(TextBlock.ForegroundProperty);
            NotesBtn.Visibility = Visibility.Collapsed;
        }
        UpdateBtn.IsEnabled = true;
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        UpdateBtn.IsEnabled = false;
        string? error;
        try
        {
            if (App.Current2.AvailableUpdate == null)
            {
                UpdateText.Text = "Checking GitHub…";
                error = await App.Current2.CheckForUpdates(manual: true);
            }
            else
            {
                UpdateText.Text = "Downloading…";
                var progress = new Progress<double>(f => UpdateText.Text = $"Downloading… {f:P0}");
                error = await App.Current2.InstallUpdate(progress);
            }
        }
        finally { _updateBusy = false; }
        RefreshUpdateUI();
        if (error != null) UpdateText.Text = error;
    }

    void Notes_Click(object sender, RoutedEventArgs e)
    {
        if (App.Current2.AvailableUpdate is { } u) Updater.OpenInBrowser(u.PageUrl);
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pages == null) return;
        for (int i = 0; i < _pages.Length; i++) _pages[i].Visibility = Nav.SelectedIndex == i ? Visibility.Visible : Visibility.Collapsed;
        if (Nav.SelectedIndex == NavOled) { _loading = true; LoadOled(); _loading = false; }
        if (Nav.SelectedIndex == NavCursor) Dispatcher.BeginInvoke(DrawDiagram, System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
