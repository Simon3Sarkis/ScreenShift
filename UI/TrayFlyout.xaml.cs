using System.Windows;
using System.Windows.Controls;
using ScreenShift.Core;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>Windows 11-style tray flyout. Created once, then hidden/shown.</summary>
public partial class TrayFlyout : Window
{
    public TrayFlyout()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
    }

    void Reload()
    {
        var s = App.Settings;
        var items = s.Profiles.Select(p => new
        {
            Profile = p,
            p.Name,
            HotkeyText = p.Hotkey?.ToString() ?? "",
            IsActive = p.Id == s.LastProfileId,
            ActiveVisibility = p.Id == s.LastProfileId ? Visibility.Visible : Visibility.Collapsed,
        }).ToList();
        List.ItemsSource = items;
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BuildTiles();
        BuildBrightness();
        var u = App.Current2.AvailableUpdate;
        UpdateRow.Visibility = u != null ? Visibility.Visible : Visibility.Collapsed;
        if (u != null) UpdateRowText.Text = $"Update available: {u.Version}";
    }

    void Update_Click(object sender, RoutedEventArgs e) { Hide(); App.Current2.ShowSettingsPage(); }

    public void ShowAt(POINT anchor)
    {
        Reload();
        Popup.ShowAt(this, anchor, (work, _, w, h) =>
        {
            int x = Math.Clamp(anchor.X - w / 2, work.Left + 12, work.Right - w - 12);
            int y = anchor.Y >= work.Bottom - 4 ? work.Bottom - h - 12      // taskbar at the bottom
                  : anchor.Y <= work.Top + 4 ? work.Top + 12                // taskbar at the top
                  : Math.Clamp(anchor.Y - h / 2, work.Top + 12, work.Bottom - h - 12);
            return new POINT(x, y);
        }, activate: true);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!App.IsExiting && !Dispatcher.HasShutdownStarted) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    void Profile_Click(object sender, RoutedEventArgs e)
    {
        var p = (Profile)((Button)sender).Tag;
        Hide();
        _ = App.Current2.ApplyProfile(p);
    }

    void BuildTiles()
    {
        Tiles.Children.Clear();
        foreach (var t in App.Current2.QuickToggles())
        {
            bool on = t.Get();
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = t.Glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), FontSize = 16, Margin = new Thickness(0, 0, 0, 6) });
            label.Children.Add(new TextBlock { Text = t.Short ?? t.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            var tile = new System.Windows.Controls.Primitives.ToggleButton { Content = label, IsChecked = on, Style = (Style)FindResource("QuickTile") };
            tile.ToolTip = t.Hint is { Length: > 0 } h ? $"{t.Name} ({h})" : t.Name;
            System.Windows.Automation.AutomationProperties.SetName(tile, t.Name);
            tile.Click += (_, _) =>
            {
                t.Set(tile.IsChecked == true);
                tile.IsChecked = t.Get();   // some switches can be refused (no HDR screen, policy)
            };
            Tiles.Children.Add(tile);
        }
    }

    void BuildBrightness()
    {
        Brightness.Children.Clear();

        // Quick HDR preset & desktop gamma pause bar when HDR tuning is active
        if (App.Current2.HdrTuningOn)
        {
            var hdrRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hdrRow.ColumnDefinitions.Add(new ColumnDefinition());
            hdrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var presets = Core.HdrTuning.HdrPresets.BuiltIn.Concat(App.Settings.HdrPresets).ToList();
            var activePreset = App.Settings.HdrTunes.FirstOrDefault(t => t.Enabled)?.ActivePreset ?? "";
            var items = new List<(string, string)> { ("HDR preset…", "") };
            items.AddRange(presets.Select(p => (p.Name, p.Name)));
            var box = Cards.Combo(items, presets.Any(p => p.Name.Equals(activePreset, StringComparison.OrdinalIgnoreCase)) ? activePreset : "", name =>
            {
                if (name.Length > 0) App.Current2.ApplyHdrPreset(name);
            }, 190);
            box.Height = 28;
            box.FontSize = 12;
            hdrRow.Children.Add(box);

            var pauseBtn = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = "Pause γ", Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0), IsChecked = Core.HdrTuning.HdrTuner.PauseSdrCurve,
                ToolTip = "Pause the HDR desktop gamma curve while watching an HDR movie",
            };
            pauseBtn.Click += (_, _) => App.Current2.SetHdrGammaPaused(pauseBtn.IsChecked == true);
            Grid.SetColumn(pauseBtn, 1);
            hdrRow.Children.Add(pauseBtn);
            Brightness.Children.Add(hdrRow);
        }

        // Windows SDR content brightness sliders for active HDR screens (works on OLED TVs and HDR monitors where DDC is locked)
        var hdrTargets = Core.HdrTuning.HdrTuner.Targets().Where(t => t.On).ToList();
        foreach (var t in hdrTargets)
        {
            double sw = Core.HdrTuning.HdrTuner.SdrWhite(t);
            if (sw <= 0) continue;
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, Brightness.Children.Count == 0 ? 0 : 6, 0, 0) };
            head.Children.Add(new TextBlock { Text = Osd.Hdr, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            head.Children.Add(new TextBlock { Text = $"{t.Name} (SDR white)", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Brightness.Children.Add(head);

            var sl = new Slider { Minimum = 80, Maximum = 480, Value = Math.Clamp(sw, 80, 480), TickFrequency = 4, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
            var val = new TextBlock { Text = $"{sw:0} nits", FontSize = 12, Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            val.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(sl);
            Grid.SetColumn(val, 1);
            row.Children.Add(val);
            var target = t;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            double pending = sw;
            timer.Tick += (_, _) => { timer.Stop(); double w = pending; Task.Run(() => Core.HdrTuning.HdrTuner.SetSdrWhite(target, w)); App.Current2.ApplyPictureSoon(); };
            sl.ValueChanged += (_, e) => { pending = e.NewValue; val.Text = $"{pending:0} nits"; timer.Stop(); timer.Start(); };
            Brightness.Children.Add(row);
        }

        foreach (var m in Ddc.Cached.Where(m => m.Brightness >= 0))
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, Brightness.Children.Count == 0 ? 0 : 6, 0, 0) };
            head.Children.Add(new TextBlock { Text = Osd.Brightness, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            head.Children.Add(new TextBlock { Text = m.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Brightness.Children.Add(head);
            Brightness.Children.Add(MonitorsPage.MonitorCard(m, compact: true));
        }
        BrightnessBox.Visibility = Brightness.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Sleep_Click(object sender, RoutedEventArgs e) { Hide(); ScreenPower.SleepDisplays(); }
    void Blackout_Click(object sender, RoutedEventArgs e) { Hide(); Engine.ToggleBlackout(); }
    void Emergency_Click(object sender, RoutedEventArgs e) { Hide(); App.Current2.Emergency(); }
    void Settings_Click(object sender, RoutedEventArgs e) { Hide(); App.Current2.ShowMain(); }
    void Exit_Click(object sender, RoutedEventArgs e) { Hide(); App.Current2.ExitApp(); }
}
