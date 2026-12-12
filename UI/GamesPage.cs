using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ScreenShift.Core;

namespace ScreenShift.UI;

/// <summary>"Games &amp; HDR": HDR only while games run, the game list, and a manual HDR switch.</summary>
public sealed class GamesPage : StackPanel
{
    static AppSettings S => App.Settings;
    readonly MainWindow _host;
    readonly StackPanel _list = new();
    readonly StackPanel _screens = new() { Margin = new Thickness(0, 4, 0, 0) };
    CheckBox? _master, _hdrNow;

    public GamesPage(MainWindow host)
    {
        _host = host;
        Children.Add(Cards.PageTitle("Games & HDR"));

        _master = Cards.Toggle(S.GameHdr, on => App.Current2.SetGameHdr(on));
        var gameKey = new HotkeyBox { Margin = new Thickness(0, 0, 16, 0), Width = 170 };
        host.SetupKey(gameKey, App.HkGameHdr, () => S.GameHdrHotkey, k => S.GameHdrHotkey = k);
        Children.Add(Cards.Card(Osd.Game, "Turn HDR on for games",
            "Keeps the desktop in SDR and turns HDR on only while a game from the list below runs, then back off when it closes. " +
            "HDR turns on as soon as the game starts, before its first frame, so the game sees HDR from the start.",
            Cards.Row(gameKey, _master)));

        Children.Add(Cards.Card("\uE9F5", "Add games by themselves",
            "When an app you haven't listed runs fullscreen with a 3D renderer for a few seconds, it's added as a game and HDR turns on. " +
            "Browsers, video players and calls are never added. The first time, a few games need one restart to pick HDR up.",
            Cards.Toggle(S.GameAutoDetect, on => { S.GameAutoDetect = on; App.Current2.SaveSettings(); })));

        Children.Add(Cards.Card(Osd.Display, "Screens that get HDR", null, below: _screens, descRef: null));

        _hdrNow = Cards.Toggle(Hdr.AnyOn, on => App.Current2.SetHdrNow(on));
        var hdrKey = new HotkeyBox { Margin = new Thickness(0, 0, 16, 0), Width = 170 };
        host.SetupKey(hdrKey, App.HkHdr, () => S.HdrHotkey, k => S.HdrHotkey = k);
        Children.Add(Cards.Card(Osd.Hdr, "HDR right now",
            "Windows' own \"Use HDR\" switch for every HDR screen that's on, with a shortcut. Handy for a movie or a game that isn't in the list.",
            Cards.Row(hdrKey, _hdrNow)));

        var header = new Grid { Margin = new Thickness(2, 22, 0, 8) };
        header.Children.Add(new TextBlock { Text = "Your games", Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0) });
        var add = Cards.Row(Cards.Button("Add a running app", ShowRunningMenu), Cards.Button("Add game…", BrowseForGame));
        add.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(add);
        Children.Add(header);
        Children.Add(_list);

        App.Current2.GamesChanged += () => { if (IsVisible) Reload(); };
        App.Current2.HdrChanged += () => { if (IsVisible && _hdrNow != null) _hdrNow.IsChecked = Hdr.AnyOn; };
        IsVisibleChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    public void Reload()
    {
        if (_master != null) _master.IsChecked = S.GameHdr;
        if (_hdrNow != null) _hdrNow.IsChecked = Hdr.AnyOn;
        BuildScreens();
        BuildList();
    }

    void BuildScreens()
    {
        _screens.Children.Clear();
        var hdr = Hdr.ActiveScreens().Where(s => s.Supported && s.DevicePath.Length > 0).ToList();
        foreach (var path in S.GameHdrScreens)
            if (!hdr.Any(h => h.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                var name = S.Profiles.SelectMany(p => p.Monitors).FirstOrDefault(m => m.DevicePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Name ?? "Screen";
                hdr.Add(new HdrScreen(default, 0, name + " (off right now)", path, true, false));
            }
        if (hdr.Count == 0)
        {
            _screens.Children.Add(Cards.Desc("None of the screens that are on right now support HDR. Screens are remembered when you switch to a profile with an HDR screen."));
            return;
        }
        _screens.Children.Add(Cards.Desc("None ticked: the screen the game runs on (the main display while it starts).", 0));
        _screens.Children.Add(new Border { Height = 8 });
        var wrap = new WrapPanel();
        foreach (var s in hdr)
        {
            var cb = new CheckBox { Content = s.Name, Margin = new Thickness(0, 0, 24, 0), Tag = s.DevicePath, IsChecked = S.GameHdrScreens.Contains(s.DevicePath, StringComparer.OrdinalIgnoreCase) };
            cb.Click += (_, _) =>
            {
                S.GameHdrScreens = wrap.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                App.Current2.SaveSettings();
            };
            wrap.Children.Add(cb);
        }
        _screens.Children.Add(wrap);
    }

    void BuildList()
    {
        _list.Children.Clear();
        if (S.Games.Count == 0)
        {
            _list.Children.Add(new Border
            {
                Style = (Style)FindResource("Card"),
                Child = Cards.Desc("No games yet. Start a game fullscreen and it's added here by itself, or use \"Add game…\" to pick its .exe. " +
                                   "For Steam games, the .exe is in Steam\\steamapps\\common\\<game>.", 0),
            });
        }
        foreach (var g in S.Games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)) _list.Children.Add(GameCard(g));

        if (S.GameIgnore.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var exe in S.GameIgnore.ToList())
            {
                var b = Cards.Button(exe + "  \u2715", () => { S.GameIgnore.Remove(exe); App.Current2.SaveSettings(); BuildList(); });
                b.Margin = new Thickness(0, 0, 8, 4);
                b.ToolTip = "Allow it to be added as a game again";
                wrap.Children.Add(b);
            }
            _list.Children.Add(Cards.Card("\uE8F8", "Never treated as games", "Apps you removed. Click one to allow it again.", below: wrap));
        }
    }

    UIElement GameCard(GameRule g)
    {
        bool running = App.Current2.IsGameRunning(g.Exe);
        var title = Cards.Row(Cards.Title(g.Name));
        if (running) title.Children.Add(Cards.Badge("Running"));
        else if (g.Learned) title.Children.Add(Cards.Badge("Added automatically", accent: false));

        var below = new StackPanel();
        below.Children.Add(Cards.Desc(g.Path ?? g.Exe));

        var profiles = new List<(string, string?)> { ("Keep the current layout", null) };
        profiles.AddRange(S.Profiles.Select(p => ($"Switch to {p.Name}", (string?)p.Id)));
        var profile = Cards.Combo(profiles, g.ProfileId, id => { g.ProfileId = id; App.Current2.SaveSettings(); }, 240);
        profile.ToolTip = "Switches back when the game closes";

        var hdrToggle = new CheckBox { Content = "HDR", IsChecked = g.Hdr, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) };
        hdrToggle.Click += (_, _) => { g.Hdr = hdrToggle.IsChecked == true; App.Current2.SaveSettings(); };

        var on = Cards.Toggle(g.Enabled, v => { g.Enabled = v; App.Current2.SaveSettings(); });
        on.ToolTip = "Turn this game's rule on or off";

        var more = Cards.IconButton("\uE712", "More options", () => { });
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { FontFamily = _host.FontFamily, FontSize = 14, PlacementTarget = more };
            void Item(string text, Action a) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
            Item("Rename", () => Rename(g));
            if (g.Path != null && File.Exists(g.Path)) Item("Show in folder", () => Process.Start("explorer.exe", $"/select,\"{g.Path}\"")?.Dispose());
            menu.Items.Add(new Separator());
            Item("Remove", () => { S.Games.Remove(g); App.Current2.SaveSettings(); BuildList(); });
            Item("Remove and never add it again", () =>
            {
                S.Games.Remove(g);
                if (!S.GameIgnore.Contains(g.Exe, StringComparer.OrdinalIgnoreCase)) S.GameIgnore.Add(g.Exe);
                App.Current2.SaveSettings();
                BuildList();
            });
            menu.IsOpen = true;
        };

        var card = Cards.Card(Osd.Game, "", null, Cards.Row(profile, hdrToggle, on, more), below);
        // Replace the plain title with the one carrying the badge.
        var text = (StackPanel)((Grid)card.Child).Children[1];
        text.Children.RemoveAt(0);
        text.Children.Insert(0, title);
        return card;
    }

    void Rename(GameRule g)
    {
        var box = new TextBox { Text = g.Name, MinWidth = 260 };
        var w = new Window
        {
            Title = "Rename game", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = _host, ShowInTaskbar = false,
        };
        var ok = Cards.Button("Save", () => w.DialogResult = true, accent: true, minWidth: 90);
        ok.IsDefault = true;
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(box);
        var buttons = Cards.Row(ok, Cards.Button("Cancel", () => w.DialogResult = false, minWidth: 90));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(buttons);
        w.Content = panel;
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (w.ShowDialog() == true && box.Text.Trim().Length > 0) { g.Name = box.Text.Trim(); App.Current2.SaveSettings(); BuildList(); }
    }

    void BrowseForGame()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Games and apps (*.exe)|*.exe", Title = "Pick the game's .exe" };
        var steam = @"C:\Program Files (x86)\Steam\steamapps\common";
        if (Directory.Exists(steam)) dlg.InitialDirectory = steam;
        if (dlg.ShowDialog(_host) == true) AddGame(dlg.FileName);
    }

    void ShowRunningMenu()
    {
        var menu = new ContextMenu { FontFamily = _host.FontFamily, FontSize = 14, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses().OrderBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (p.MainWindowHandle == 0 || p.Id == Environment.ProcessId || string.IsNullOrEmpty(p.MainWindowTitle)) continue;
                var path = GameWatcher.ProcessPath((uint)p.Id);
                if (path.Length == 0 || !seen.Add(path) || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) continue;
                var mi = new MenuItem { Header = $"{App.FriendlyName(path, Path.GetFileName(path))}   ({p.MainWindowTitle})" };
                mi.Click += (_, _) => AddGame(path);
                menu.Items.Add(mi);
            }
            catch { }
            finally { p.Dispose(); }
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No apps with a window are running", IsEnabled = false });
        menu.IsOpen = true;
    }

    void AddGame(string path)
    {
        var exe = Path.GetFileName(path);
        if (S.Games.FirstOrDefault(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            Osd.Show($"{existing.Name} is already in the list", Osd.Check);
            return;
        }
        S.GameIgnore.RemoveAll(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase));
        S.Games.Add(new GameRule { Exe = exe, Path = path, Name = App.FriendlyName(path, exe) });
        App.Current2.SaveSettings();
        BuildList();
    }
}
