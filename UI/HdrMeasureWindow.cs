using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenShift.Core;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>
/// Finds a screen's real brightness limits by eye, like the Windows HDR Calibration app: a fullscreen picture with true HDR brightness,
/// and a small window with the slider on top of it. While it's open the screen runs on a profile that changes nothing.
/// </summary>
public sealed class HdrMeasureWindow
{
    static HdrMeasureWindow? _open;
    internal static HdrMeasureWindow? Current => _open;

    readonly HdrTarget _t;
    readonly HdrTune _s;
    readonly Action _done;
    readonly Window _picture, _panel;
    readonly Host _host = new();
    readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold }, _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) };
    readonly TextBlock _value = new() { FontSize = 16, Width = 100, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider _slider = new() { Width = 380, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
    readonly Button _back, _next;
    readonly DispatcherTimer _redraw = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Dxgi.HdrSurface? _surface;
    int _step, _w, _h;
    bool _closing, _saved, _loading;
    double _min, _peak, _full;

    public static async void Open(HdrTarget t, HdrTune s, Window owner, Action done)
    {
        if (_open != null) { _open._panel.Activate(); return; }
        App.Current2.MeasuringHdr = true;
        var err = await Task.Run(() => HdrTuner.ApplyNeutral(t, s));
        App.Current2.SaveSettings();     // remembers the profile to go back to, even if the PC goes off now
        if (err != null)
        {
            App.Current2.MeasuringHdr = false;
            Osd.Show(err, Osd.Error, seconds: 5);
            return;
        }
        _open = new HdrMeasureWindow(t, s, owner, done);
        _open.Show();
    }

    HdrMeasureWindow(HdrTarget t, HdrTune s, Window owner, Action done)
    {
        _t = t; _s = s; _done = done;
        var basis = HdrTuner.LoadProfile(s.BaseProfile);
        (_min, _peak, _full) = HdrTuner.Limits(s, basis, t);

        _picture = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = Brushes.Black,
            Content = _host, WindowStartupLocation = WindowStartupLocation.Manual, Title = "ScreenShift HDR test picture", Cursor = Cursors.Arrow,
        };

        _back = Cards.Button("Back", () => Go(_step - 1), minWidth: 90);
        _next = Cards.Button("Next", () => { if (_step == 2) Finish(); else Go(_step + 1); }, accent: true, minWidth: 90);
        var cancel = Cards.Button("Cancel", Close, minWidth: 90);
        var row = Cards.Row(_slider, _value);
        var buttons = Cards.Row(cancel, _back, _next);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 16, 0, 0);
        var body = new StackPanel { Margin = new Thickness(20), Width = 490 };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        foreach (var c in new UIElement[] { _title, _text, row, buttons }) body.Children.Add(c);
        _panel = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, Topmost = true,
            Content = body, Title = "Measure HDR brightness", FontFamily = owner.FontFamily, FontSize = 14,
        };
        _panel.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _panel.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) _panel.DragMove(); };
        foreach (var w in new[] { _picture, _panel })
        {
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            w.Closed += (_, _) => Close();
        }
        _slider.ValueChanged += (_, _) => { if (!_loading) Store(); Draw(); };
        _redraw.Tick += (_, _) => Draw();
        App.Current2.DisplaysChanged += Close;
        App.Current2.HdrChanged += Close;
    }

    void Show()
    {
        try
        {
            var mon = Monitors.Enumerate().First(m => m.GdiName.Equals(_t.Gdi, StringComparison.OrdinalIgnoreCase));
            var b = mon.Bounds;
            _w = b.Width; _h = b.Height;
            var hwnd = new WindowInteropHelper(_picture).EnsureHandle();
            Win32.SetWindowPos(hwnd, 0, b.Left, b.Top, b.Width, b.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            _picture.Show();
            Win32.SetWindowPos(hwnd, 0, b.Left, b.Top, b.Width, b.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);   // again: the first move can change its scaling
            _picture.UpdateLayout();
            _surface = new Dxgi.HdrSurface(_host.Handle, _w, _h);
            new WindowInteropHelper(_panel).Owner = hwnd;
            Go(0);
            Popup.ShowAt(_panel, new POINT((b.Left + b.Right) / 2, (b.Top + b.Bottom) / 2), (_, r, w, h) => new POINT(r.Left + (r.Width - w) / 2, r.Bottom - h - r.Height / 20), activate: true);
            _redraw.Start();
        }
        catch (Exception ex)
        {
            Log.Write("HDR measuring failed: " + ex);
            Osd.Show("The HDR test picture couldn't be shown: " + ex.Message, Osd.Error, seconds: 6);
            Close();
        }
    }

    // ------------------------------------------------------------ steps

    // Brightness is stepped along the PQ curve, so every slider step looks about equally big.
    static double ToNits(double slider) => HdrCurve.PqToNits(slider);

    internal void Go(int step)
    {
        _step = Math.Clamp(step, 0, 2);
        _loading = true;
        (double lo, double hi, double now) = _step switch { 0 => (0.0, 2.0, _min), 1 => (100.0, 4000.0, _peak), _ => (50.0, 4000.0, Math.Min(_full, _peak)) };
        _slider.Minimum = HdrCurve.NitsToPq(lo); _slider.Maximum = HdrCurve.NitsToPq(hi);
        if (_step == 0) _slider.Minimum = 0;
        _slider.SmallChange = 0.002; _slider.LargeChange = 0.01;
        _slider.Value = _step == 0 && now <= 0 ? 0 : HdrCurve.NitsToPq(now);
        _loading = false;
        (_title.Text, _text.Text) = _step switch
        {
            0 => ("1 of 3: darkest", "Dim the room as you normally play. Move the slider right until you can just see nine squares in the black, then back left until they're gone. On an OLED that's usually all the way left."),
            1 => ("2 of 3: brightest highlight", "Start on the left and move the slider right until the squares just disappear into the bright patch. That's the most the screen can do in a small area."),
            _ => ("3 of 3: whole screen", "The same with the whole screen lit. It's very bright: look away if it hurts. OLED screens reach much less here than in the step before."),
        };
        _back.IsEnabled = _step > 0;
        _next.Content = _step == 2 ? "Save" : "Next";
        Draw();
    }

    void Store()
    {
        double v = _slider.Value <= 0 ? 0 : ToNits(_slider.Value);
        if (_step == 0) _min = v < 0.0005 ? 0 : v; else if (_step == 1) _peak = Math.Round(v); else _full = Math.Round(v);
    }

    void Draw()
    {
        double v = _slider.Value <= 0 ? 0 : ToNits(_slider.Value);
        _value.Text = _step == 0 ? $"{v:0.000} nits" : $"{v:0} nits";
        if (_surface == null || _closing) return;
        const double Max = 10000;
        var r = new List<(int, int, int, int, double, double, double)>();
        // Peak: a patch of 10% of the screen. Whole screen: everything.
        int side = (int)Math.Sqrt(_w * (double)_h * 0.10);
        int pw = _step == 2 ? _w : side, ph = _step == 2 ? _h : side;
        int x = (_w - pw) / 2, y = _step == 2 ? 0 : (_h - ph) / 2 - _h / 12;
        double back = _step == 0 ? 0 : Max;
        r.Add((x, y, pw, ph, back, back, back));
        // 3 x 3 squares with the brightness of the slider
        int cell = side / 7, cx = _w / 2, cy = _step == 2 ? _h / 2 - _h / 12 : y + ph / 2;
        for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
                r.Add((cx + i * 2 * cell - cell / 2, cy + j * 2 * cell - cell / 2, cell, cell, v, v, v));
        try { _surface.Draw(r); }
        catch (Exception ex) { Log.Write("HDR picture failed: " + ex.Message); Close(); }
    }

    void Finish()
    {
        _s.MinNits = Math.Round(_min, 4);
        _s.PeakNits = _peak;
        _s.FullFrameNits = Math.Min(_full, _peak);
        _s.Enabled = true;
        _saved = true;
        Close();
    }

    internal async void Close()
    {
        if (_closing) return;
        _closing = true;
        _redraw.Stop();
        App.Current2.DisplaysChanged -= Close;
        App.Current2.HdrChanged -= Close;
        _surface?.Dispose();
        _surface = null;
        _panel.Close();
        _picture.Close();
        _open = null;
        var err = await App.Current2.ApplyTune(_t);     // puts the tuning, or the profile from before, back
        App.Current2.MeasuringHdr = false;
        if (err != null) Osd.Show(err, Osd.Error, seconds: 5);
        else if (_saved) Osd.Show($"Saved: highlights {_s.PeakNits:0} nits, whole screen {_s.FullFrameNits:0} nits", Osd.Check, seconds: 3);
        _done();
    }

    /// <summary>A plain child window for DirectX to draw in.</summary>
    sealed class Host : HwndHost
    {
        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            var h = Win32.CreateWindowExW(0, "STATIC", "", 0x40000000 | 0x10000000 /*WS_CHILD | WS_VISIBLE*/, 0, 0, 100, 100, parent.Handle, 0, 0, 0);
            return new HandleRef(this, h);
        }
        protected override void DestroyWindowCore(HandleRef hwnd) => Win32.DestroyWindow(hwnd.Handle);
    }
}
