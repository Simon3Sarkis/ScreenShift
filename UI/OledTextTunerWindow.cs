using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenShift.Core;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>
/// Interactive pixel-exact DirectWrite preview window: compares Windows RGB ClearType vs your OLED tuning
/// live in both Dark Mode and Light Mode with zero app restarts.
/// </summary>
public sealed class OledTextTunerWindow : Window
{
    static readonly DirectWrite.TextLine[] SampleLines =
    [
        new("Segoe UI", 14.5f, 600, "OLED Text Clarity — Dark & Light Fringing Check", 10),
        new("Segoe UI", 12.0f, 400, "The quick brown fox jumps over the lazy dog. Il1|O0 1234567890", 34),
        new("Segoe UI", 10.5f, 400, "Small UI text at 10.5px: look closely at top/bottom edges for green or magenta tint.", 55),
        new("Consolas", 11.5f, 400, "if (l <= bf) return 0; // const double gamma = 1.90; [M][W][H]", 77),
        new("Consolas", 10.5f, 400, "========== ---------- |||||||||| //////////// 0123456789", 97),
    ];

    readonly OledTextSettings _working;
    readonly Action _onApplied;
    readonly Image _darkRef = MakeImg(), _darkLive = MakeImg(), _lightRef = MakeImg(), _lightLive = MakeImg();
    readonly TextBlock _liveLabel = new() { FontWeight = FontWeights.SemiBold, FontSize = 12 };
    readonly ComboBox _presetBox, _geomBox;
    readonly Slider _ctSlider, _gammaSlider, _contrastSlider;
    readonly TextBlock _ctVal, _gammaVal, _contrastVal;
    bool _syncing;
    double _dpiScale = 1.0;

    static Image MakeImg()
    {
        var img = new Image { Stretch = Stretch.None, SnapsToDevicePixels = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        return img;
    }

    public OledTextTunerWindow(Window owner, OledTextSettings current, Action onApplied)
    {
        _onApplied = onApplied;
        _working = new OledTextSettings
        {
            Enabled = true,
            Preset = current.Preset,
            Mode = current.Mode,
            Weight = current.Weight,
            GammaLevel = current.GammaLevel > 0 ? current.GammaLevel : 1900,
            PixelStructure = current.PixelStructure,
            ClearTypeLevel = current.ClearTypeLevel,
            GrayscaleContrast = current.GrayscaleContrast,
            EnhancedContrast = current.EnhancedContrast,
            LegacyGdi = current.LegacyGdi,
            Screens = [.. current.Screens],
        };

        Title = "Live OLED Text Tuner";
        Owner = owner;
        Width = 900;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = "Live OLED text tuner", FontSize = 20, FontWeight = FontWeights.SemiBold });
        root.Children.Add(Cards.Desc("Drag this window onto your OLED screen. Both columns are rendered 1:1 in real DirectWrite pixels—no app restart needed while tuning.", 4));

        // 2x2 comparison grid: Left = Windows RGB ClearType default, Right = Live OLED tuning
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var refLabel = new TextBlock { Text = "Reference: Windows RGB ClearType (100%, γ 1.80)", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(2, 0, 0, 6) };
        refLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _liveLabel.Margin = new Thickness(2, 0, 0, 6);
        _liveLabel.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");

        Grid.SetRow(refLabel, 0); Grid.SetColumn(refLabel, 0); grid.Children.Add(refLabel);
        Grid.SetRow(_liveLabel, 0); Grid.SetColumn(_liveLabel, 2); grid.Children.Add(_liveLabel);

        Border Wrap(Image img, bool dark)
        {
            var b = new Border
            {
                Child = img, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), ClipToBounds = true,
                Background = dark ? new SolidColorBrush(Color.FromRgb(18, 18, 20)) : new SolidColorBrush(Color.FromRgb(250, 250, 250)),
            };
            b.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            return b;
        }

        var dRef = Wrap(_darkRef, true); Grid.SetRow(dRef, 1); Grid.SetColumn(dRef, 0); grid.Children.Add(dRef);
        var dLive = Wrap(_darkLive, true); Grid.SetRow(dLive, 1); Grid.SetColumn(dLive, 2); grid.Children.Add(dLive);
        var lRef = Wrap(_lightRef, false); Grid.SetRow(lRef, 3); Grid.SetColumn(lRef, 0); grid.Children.Add(lRef);
        var lLive = Wrap(_lightLive, false); Grid.SetRow(lLive, 3); Grid.SetColumn(lLive, 2); grid.Children.Add(lLive);
        root.Children.Add(grid);

        // Controls
        _presetBox = Cards.Combo(new[]
        {
            ("QD-OLED (triangular RGB)", OledPanelPreset.QdOled),
            ("WOLED (grayscale, crisp stems)", OledPanelPreset.Woled),
            ("WOLED (soft ClearType 35%)", OledPanelPreset.WoledSharp),
            ("BGR panel", OledPanelPreset.Bgr),
            ("Custom", OledPanelPreset.Custom),
        }, _working.Preset, p =>
        {
            if (_syncing || p == OledPanelPreset.Custom) return;
            _working.ApplyPreset(p);
            SyncControls();
            RenderAll();
        }, 240);

        _geomBox = Cards.Combo(new[]
        {
            ("Grayscale (no color fringes)", 0),
            ("RGB subpixels", 1),
            ("BGR subpixels", 2),
        }, _working.PixelStructure, g =>
        {
            if (_syncing) return;
            _working.PixelStructure = g;
            _working.Mode = g == 0 ? TextFixMode.NoFringes : TextFixMode.Softer;
            if (g == 0) _working.ClearTypeLevel = 0;
            else if (_working.ClearTypeLevel == 0) _working.ClearTypeLevel = 50;
            _working.Preset = OledPanelPreset.Custom;
            SyncControls();
            RenderAll();
        }, 230);

        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var pLbl = Cards.Title("Preset"); pLbl.VerticalAlignment = VerticalAlignment.Center; pLbl.Margin = new Thickness(0, 0, 10, 0);
        var gLbl = Cards.Title("Subpixel mode"); gLbl.VerticalAlignment = VerticalAlignment.Center; gLbl.Margin = new Thickness(24, 0, 10, 0);
        topRow.Children.Add(pLbl); topRow.Children.Add(_presetBox); topRow.Children.Add(gLbl); topRow.Children.Add(_geomBox);
        root.Children.Add(topRow);

        (_ctSlider, _ctVal) = MakeSliderRow(root, "ClearType strength", 0, 100, 5, v => $"{v:0}%", v =>
        {
            _working.ClearTypeLevel = (int)v;
            _working.Preset = OledPanelPreset.Custom;
            SyncPresetOnly();
            RenderLive();
        });
        (_gammaSlider, _gammaVal) = MakeSliderRow(root, "Gamma (edge blend)", 1000, 2200, 50, v => $"{v / 1000.0:0.00}", v =>
        {
            _working.GammaLevel = (int)v;
            _working.Preset = OledPanelPreset.Custom;
            SyncPresetOnly();
            RenderLive();
        });
        (_contrastSlider, _contrastVal) = MakeSliderRow(root, "Stem contrast / weight", 0, 300, 10, v => $"{v:0}%", v =>
        {
            if (_working.PixelStructure == 0) _working.GrayscaleContrast = (int)v;
            else _working.EnhancedContrast = (int)v;
            _working.Preset = OledPanelPreset.Custom;
            SyncPresetOnly();
            RenderLive();
        });

        // Screen jump + buttons
        var bottom = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        var screens = Monitors.Enumerate();
        if (screens.Count > 1)
        {
            var ids = Monitors.Identify();
            var moveBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            var lbl = Cards.Desc("Move to:", 6); lbl.Margin = new Thickness(0, 6, 8, 0);
            moveBtns.Children.Add(lbl);
            foreach (var m in screens)
            {
                var name = ids.TryGetValue(m.GdiName, out var info) ? info.Name : m.Name;
                var b = Cards.Button(name, () => MoveToScreen(m));
                b.Margin = new Thickness(0, 0, 6, 0);
                moveBtns.Children.Add(b);
            }
            bottom.Children.Add(moveBtns);
        }

        var actions = Cards.Row(
            Cards.Button("Cancel", () => DialogResult = false, minWidth: 90),
            Cards.Button("Apply & save", () =>
            {
                current.Enabled = true;
                current.Preset = _working.Preset;
                current.Mode = _working.PixelStructure == 0 ? TextFixMode.NoFringes : TextFixMode.Softer;
                current.PixelStructure = _working.PixelStructure;
                current.ClearTypeLevel = _working.PixelStructure == 0 ? 0 : _working.ClearTypeLevel;
                current.GammaLevel = _working.GammaLevel;
                current.GrayscaleContrast = _working.GrayscaleContrast;
                current.EnhancedContrast = _working.EnhancedContrast;
                DialogResult = true;
                _onApplied();
            }, accent: true, minWidth: 110));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        bottom.Children.Add(actions);
        root.Children.Add(bottom);

        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        Loaded += (_, _) => { _dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX; SyncControls(); RenderAll(); };
        DpiChanged += (_, e) => { _dpiScale = e.NewDpi.DpiScaleX; RenderAll(); };
    }

    void MoveToScreen(LiveMonitor m)
    {
        double scale = m.Scale > 0 ? m.Scale : 1.0;
        Left = (m.Bounds.Left + (m.Bounds.Width - ActualWidth * scale) / 2) / scale;
        Top = (m.Bounds.Top + (m.Bounds.Height - ActualHeight * scale) / 2) / scale;
        _dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        RenderAll();
    }

    (Slider, TextBlock) MakeSliderRow(StackPanel parent, string label, double min, double max, double step, Func<double, string> fmt, Action<double> onChange)
    {
        var sl = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        val.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var t = Cards.Title(label); t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        Grid.SetColumn(sl, 1); row.Children.Add(sl);
        Grid.SetColumn(val, 2); row.Children.Add(val);
        sl.ValueChanged += (_, e) =>
        {
            val.Text = fmt(e.NewValue);
            if (!_syncing) onChange(e.NewValue);
        };
        parent.Children.Add(row);
        return (sl, val);
    }

    void SyncPresetOnly()
    {
        _syncing = true;
        SelectTag(_presetBox, _working.Preset);
        _syncing = false;
    }

    void SyncControls()
    {
        _syncing = true;
        SelectTag(_presetBox, _working.Preset);
        SelectTag(_geomBox, _working.PixelStructure);
        _ctSlider.IsEnabled = _working.PixelStructure != 0;
        _ctSlider.Value = _working.PixelStructure == 0 ? 0 : _working.ClearTypeLevel;
        _ctVal.Text = $"{_ctSlider.Value:0}%";
        _gammaSlider.Value = Math.Clamp(_working.GammaLevel, 1000, 2200);
        _gammaVal.Text = $"{_gammaSlider.Value / 1000.0:0.00}";
        _contrastSlider.Value = _working.PixelStructure == 0 ? _working.GrayscaleContrast : _working.EnhancedContrast;
        _contrastVal.Text = $"{_contrastSlider.Value:0}%";
        _syncing = false;
    }

    static void SelectTag<T>(ComboBox box, T value)
    {
        for (int i = 0; i < box.Items.Count; i++)
            if (box.Items[i] is ComboBoxItem { Tag: T v } && EqualityComparer<T>.Default.Equals(v, value)) { box.SelectedIndex = i; return; }
    }

    void RenderAll()
    {
        const int W = 420, H = 122;
        _darkRef.Source = DirectWrite.RenderPreview(W, H, _dpiScale, darkMode: true, 1.8f, 0.5f, 0.5f, 1.0f, 1, SampleLines);
        _lightRef.Source = DirectWrite.RenderPreview(W, H, _dpiScale, darkMode: false, 1.8f, 0.5f, 0.5f, 1.0f, 1, SampleLines);
        RenderLive();
    }

    void RenderLive()
    {
        const int W = 420, H = 122;
        float g = Math.Clamp(_working.GammaLevel / 1000f, 1.0f, 2.2f);
        float ec = Math.Clamp(_working.EnhancedContrast / 100f, 0f, 3f);
        float gec = Math.Clamp(_working.GrayscaleContrast / 100f, 0f, 3f);
        float ct = _working.PixelStructure == 0 ? 0f : Math.Clamp(_working.ClearTypeLevel / 100f, 0f, 1f);
        string geom = _working.PixelStructure switch { 0 => "Grayscale", 1 => "RGB", _ => "BGR" };
        _liveLabel.Text = $"Your tuning: {geom} · CT {Math.Round(ct * 100):0}% · γ {g:0.00} · Contrast {Math.Round((_working.PixelStructure == 0 ? gec : ec) * 100):0}%";
        _darkLive.Source = DirectWrite.RenderPreview(W, H, _dpiScale, darkMode: true, g, ec, gec, ct, _working.PixelStructure, SampleLines);
        _lightLive.Source = DirectWrite.RenderPreview(W, H, _dpiScale, darkMode: false, g, ec, gec, ct, _working.PixelStructure, SampleLines);
    }
}
