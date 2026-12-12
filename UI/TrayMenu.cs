using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>One line of the tray menu.</summary>
public abstract record MenuEntry;
public sealed record MenuHeader(string Text) : MenuEntry;
public sealed record MenuSeparator : MenuEntry;
/// <summary>A clickable row. <paramref name="Checked"/> null = plain action, true/false = on/off item.</summary>
public sealed record MenuItemEntry(string Glyph, string Text, Action Click, string? Hint = null, bool? Checked = null,
    bool Enabled = true, bool Bold = false, bool KeepOpen = false) : MenuEntry;

/// <summary>
/// Right-click tray menu: a Windows 11-style menu with labeled rows, check marks for on/off items and
/// the shortcut next to each profile. Arrow keys move, Enter/Space picks, Escape or clicking elsewhere closes.
/// Built fresh every time it opens, so it always shows the live state. Created once, then hidden/shown.
/// </summary>
public sealed class TrayMenu : Window
{
    readonly StackPanel _rows = new() { Margin = new Thickness(4) };
    Func<List<MenuEntry>>? _source;

    public TrayMenu()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "ScreenShift menu";
        MinWidth = 280;
        MaxWidth = 420;
        KeyboardNavigation.SetDirectionalNavigation(_rows, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(_rows, KeyboardNavigationMode.Cycle);

        var border = new Border { Child = _rows, BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;

        Deactivated += (_, _) => Hide();
        PreviewKeyDown += OnKey;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;
            case Key.Down or Key.Up:
                var dir = e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous;
                if (Keyboard.FocusedElement is UIElement f && _rows.IsAncestorOf((DependencyObject)f)) f.MoveFocus(new TraversalRequest(dir));
                else FocusEdge(e.Key == Key.Down);
                e.Handled = true;
                break;
            case Key.Home or Key.End:
                FocusEdge(e.Key == Key.Home);
                e.Handled = true;
                break;
        }
    }

    void FocusEdge(bool first)
    {
        var buttons = _rows.Children.OfType<Button>().Where(b => b.IsEnabled).ToList();
        (first ? buttons.FirstOrDefault() : buttons.LastOrDefault())?.Focus();
    }

    public void ShowAt(POINT anchor, Func<List<MenuEntry>> source)
    {
        _source = source;
        Rebuild();
        // Like a normal context menu: open up and to the left of the cursor when the taskbar is at the bottom.
        Popup.ShowAt(this, anchor, (work, _, w, h) =>
        {
            int x = anchor.X - w >= work.Left ? anchor.X - w : anchor.X;
            int y = anchor.Y - h >= work.Top ? anchor.Y - h : anchor.Y;
            return new POINT(Math.Clamp(x, work.Left + 4, work.Right - w - 4), Math.Clamp(y, work.Top + 4, work.Bottom - h - 4));
        }, activate: true);
    }

    void Rebuild()
    {
        _rows.Children.Clear();
        if (_source == null) return;
        foreach (var entry in _source())
        {
            switch (entry)
            {
                case MenuHeader h:
                    var t = new TextBlock { Text = h.Text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, _rows.Children.Count == 0 ? 6 : 8, 12, 4) };
                    t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                    _rows.Children.Add(t);
                    break;
                case MenuSeparator:
                    var line = new Border { Height = 1, Margin = new Thickness(-4, 4, -4, 4) };
                    line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
                    _rows.Children.Add(line);
                    break;
                case MenuItemEntry i:
                    _rows.Children.Add(MakeRow(i));
                    break;
            }
        }
    }

    Button MakeRow(MenuItemEntry i)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock { Text = i.Glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        if (i.Checked == true || i.Bold) icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(icon);

        var text = new TextBlock { Text = i.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = i.Bold ? FontWeights.SemiBold : FontWeights.Normal };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(right, 2);
        if (i.Hint is { Length: > 0 })
        {
            var hint = new TextBlock { Text = i.Hint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            right.Children.Add(hint);
        }
        if (i.Checked is bool on)
        {
            // A small switch, so on/off items read the same way as in Windows' quick settings.
            var track = new Border { Width = 30, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var knob = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3, 0, 3, 0) };
            track.SetResourceReference(Border.BackgroundProperty, on ? "AccentFillColorDefaultBrush" : "ControlAltFillColorSecondaryBrush");
            track.SetResourceReference(Border.BorderBrushProperty, on ? "AccentFillColorDefaultBrush" : "TextFillColorSecondaryBrush");
            knob.SetResourceReference(Border.BackgroundProperty, on ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            track.Child = knob;
            right.Children.Add(track);
        }
        grid.Children.Add(right);

        var b = new Button { Content = grid, Style = (Style)FindResource("MenuRow"), IsEnabled = i.Enabled };
        System.Windows.Automation.AutomationProperties.SetName(b, i.Checked is bool c ? $"{i.Text}, {(c ? "on" : "off")}" : i.Text);
        b.Click += (_, _) =>
        {
            if (!i.KeepOpen) Hide();
            i.Click();
            if (i.KeepOpen) { int idx = _rows.Children.IndexOf(b); Rebuild(); (_rows.Children[idx] as Button)?.Focus(); }
        };
        return b;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!App.IsExiting && !Dispatcher.HasShutdownStarted) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }
}
