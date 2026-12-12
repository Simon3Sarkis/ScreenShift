using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ScreenShift.UI;

/// <summary>Builds Windows 11 settings-style cards in code, matching the styles in App.xaml.</summary>
public static class Cards
{
    static object R(string key) => Application.Current.FindResource(key);

    public static TextBlock PageTitle(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return t;
    }

    public static TextBlock Header(string text, bool first = false)
    {
        var t = new TextBlock { Text = text, Style = (Style)R("SectionHeader") };
        if (first) t.Margin = new Thickness(2, 0, 0, 8);
        return t;
    }

    public static TextBlock Desc(string text, double top = 2) => new() { Text = text, Style = (Style)R("CardDesc"), Margin = new Thickness(0, top, 0, 0) };

    public static TextBlock Title(string text) => new() { Text = text, Style = (Style)R("CardTitle") };

    public static TextBlock Icon(string glyph) => new() { Text = glyph, Style = (Style)R("CardIcon") };

    /// <summary>Icon | title + description (+ extra content below) | right-hand controls.</summary>
    public static Border Card(string glyph, string title, string? desc, UIElement? right = null, UIElement? below = null, Action<TextBlock>? descRef = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Icon(glyph));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(Title(title));
        if (desc != null) { var d = Desc(desc); text.Children.Add(d); descRef?.Invoke(d); }
        if (below != null) text.Children.Add(below);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (right != null)
        {
            if (right is FrameworkElement fe && fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        return new Border { Style = (Style)R("Card"), Child = grid };
    }

    public static CheckBox Toggle(bool on, Action<bool> changed)
    {
        var cb = new CheckBox { Style = (Style)R("ToggleSwitch"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        cb.Click += (_, _) => changed(cb.IsChecked == true);
        return cb;
    }

    public static ComboBox Combo<T>(IEnumerable<(string Label, T Value)> items, T selected, Action<T> changed, double width = 200)
    {
        var box = new ComboBox { Width = width, VerticalAlignment = VerticalAlignment.Center };
        int i = 0, sel = -1;
        foreach (var (label, value) in items)
        {
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (EqualityComparer<T>.Default.Equals(value, selected)) sel = i;
            i++;
        }
        box.SelectedIndex = sel;
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: T v }) changed(v); };
        return box;
    }

    public static Button Button(string text, Action click, bool accent = false, double minWidth = 0)
    {
        var b = new Button { Content = text, Height = 32, MinWidth = minWidth, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(12, 0, 12, 0) };
        if (accent) b.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        b.Click += (_, _) => click();
        return b;
    }

    public static Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, Style = (Style)R("IconButton"), ToolTip = tip };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < children.Length; i++)
        {
            if (i > 0 && children[i] is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(8, 0, 0, 0);
            sp.Children.Add(children[i]);
        }
        return sp;
    }

    public static Border Badge(string text, bool accent = true)
    {
        var b = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, accent ? "AccentFillColorDefaultBrush" : "ControlAltFillColorSecondaryBrush");
        var t = new TextBlock { Text = text, FontSize = 11 };
        t.SetResourceReference(TextBlock.ForegroundProperty, accent ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        b.Child = t;
        return b;
    }

    public static FontFamily IconFont => (FontFamily)R("IconFont");
}
