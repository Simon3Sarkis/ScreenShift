using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenShift.Core;

namespace ScreenShift.UI;

/// <summary>"Monitor controls": brightness, contrast and input of each screen, set in the monitor itself over DDC/CI.</summary>
public sealed class MonitorsPage : StackPanel
{
    readonly StackPanel _list = new();
    readonly TextBlock _note;
    bool _scanning;

    public MonitorsPage(MainWindow host)
    {
        Children.Add(Cards.PageTitle("Monitor controls"));
        _note = Cards.Desc("These are the monitor's own settings (the ones in its on-screen menu), changed over the video cable with DDC/CI. " +
                           "TVs and laptop panels usually don't support it.", 0);
        _note.Margin = new Thickness(2, 0, 0, 12);
        Children.Add(_note);
        Children.Add(_list);
        var rescan = Cards.Button("Look again", () => _ = Scan());
        rescan.HorizontalAlignment = HorizontalAlignment.Left;
        rescan.Margin = new Thickness(0, 8, 0, 0);
        Children.Add(rescan);
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Scan(); };
        App.Current2.DisplaysChanged += () => { if (IsVisible) _ = Scan(); };
    }

    async Task Scan()
    {
        if (_scanning) return;
        _scanning = true;
        _list.Children.Clear();
        _list.Children.Add(Cards.Card("", "Asking the monitors…", "This takes a moment: each monitor answers over the cable."));
        try
        {
            var mons = await Task.Run(Ddc.Scan);
            _list.Children.Clear();
            if (mons.Count == 0) _list.Children.Add(Cards.Card(Osd.Display, "No screens found", null));
            foreach (var m in mons) _list.Children.Add(MonitorCard(m));
        }
        catch (Exception ex)
        {
            Log.Write("DDC scan failed: " + ex);
            _list.Children.Clear();
            _list.Children.Add(Cards.Card(Osd.Error, "Couldn't ask the monitors", ex.Message));
        }
        finally { _scanning = false; }
    }

    internal static UIElement MonitorCard(DdcMonitor m, bool compact = false)
    {
        if (!m.Supported)
            return Cards.Card(Osd.Display, m.Name,
                "Doesn't answer DDC/CI. If it's a monitor, turn on \"DDC/CI\" in its own menu (often under Settings or General). TVs and laptop screens don't support it.");

        var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (m.Brightness >= 0) body.Children.Add(SliderRow("Brightness", m.Brightness, m.BrightnessMax, v => Ddc.SetBrightness(m, v), compact));
        if (m.Contrast >= 0 && !compact) body.Children.Add(SliderRow("Contrast", m.Contrast, m.ContrastMax, v => Ddc.SetContrast(m, v), compact));
        if (m.Inputs.Count > 1 && !compact)
        {
            var box = Cards.Combo(m.Inputs.Select(i => (Ddc.InputName(i), i)), m.Input, v =>
            {
                Task.Run(() => Ddc.SetInput(m, v));
                Osd.Show($"{m.Name}: switching to {Ddc.InputName(v)}", Osd.Input, seconds: 3);
            }, 200);
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = "Input", VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.FindResource("CardTitle") });
            Grid.SetColumn(box, 1);
            box.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(box);
            body.Children.Add(row);
            body.Children.Add(Cards.Desc("Switching the input shows the other device (console, laptop) on this screen. Switch back with the monitor's own buttons, or here if the PC is on another screen.", 6));
        }
        if (compact) return body;
        return Cards.Card(Osd.Display, m.Name, null, below: body);
    }

    static Grid SliderRow(string label, int value, int max, Func<int, bool> set, bool compact)
    {
        var row = new Grid { Margin = new Thickness(0, compact ? 2 : 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 0 : 110) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        if (!compact) row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.FindResource("CardTitle") });

        var slider = new Slider { Minimum = 0, Maximum = max, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = Math.Max(1, max / 10), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        var text = new TextBlock { Text = Pct(value, max), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(text, 2);
        row.Children.Add(text);

        // The monitor is slow to answer: send only the latest value, at most every 150 ms.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        int pending = value;
        timer.Tick += (_, _) => { timer.Stop(); int v = pending; Task.Run(() => set(v)); };
        slider.ValueChanged += (_, e) => { pending = (int)e.NewValue; text.Text = Pct(pending, max); timer.Stop(); timer.Start(); };
        return row;
    }

    static string Pct(int v, int max) => max == 100 ? $"{v}%" : $"{v}/{max}";
}
