using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenShift.Core;
using ScreenShift.Core.Color;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>
/// "Arrange displays": every connected screen on one page. Drag screens around, turn them on or off, pick the main display,
/// resolution, refresh rate, scale, orientation, HDR and the driver's color output, then press Apply once.
/// Nothing changes until Apply, and Apply always asks "keep changes?" so a black screen reverts by itself.
/// </summary>
public sealed class LayoutPage : StackPanel
{
    readonly MainWindow _host;
    readonly Canvas _canvas = new() { Height = 300, ClipToBounds = true, Background = Brushes.Transparent };
    readonly StackPanel _details = new();
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    readonly Button _apply, _undo;
    readonly TextBox _profileName = new() { Width = 220, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _save;

    List<ScreenConfig> _live = [];     // as Windows has it now
    List<ScreenConfig> _edit = [];     // what the user is building
    string? _selected;                 // ScreenConfig.Key
    bool _dirty, _busy;

    // drag state
    ScreenConfig? _drag;
    Point _dragStart;
    int _dragX0, _dragY0;
    double _k = 1, _ox, _oy;
    int _minX, _minY;

    public LayoutPage(MainWindow host)
    {
        _host = host;
        Children.Add(Cards.PageTitle("Arrange displays"));

        var canvasCard = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16) };
        var cc = new StackPanel();
        cc.Children.Add(_canvas);
        cc.Children.Add(Cards.Desc("Drag screens to match how they sit on your desk. Click a screen to change it. Screens that are off are shown faded on the right.", 10));
        canvasCard.Child = cc;
        Children.Add(canvasCard);

        _apply = Cards.Button("Apply", () => _ = Apply(), accent: true, minWidth: 110);
        _undo = Cards.Button("Undo changes", () => Reload(force: true));
        var bar = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        var left = Cards.Row(Cards.Button("Identify", Identify), Cards.Button("Refresh", () => Reload(force: true)));
        bar.Children.Add(left);
        var right = Cards.Row(_status, _undo, _apply);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(right);
        Children.Add(bar);

        Children.Add(_details);

        Children.Add(Cards.Header("Save this setup"));
        _save = Cards.Button("Save as profile", SaveProfile, minWidth: 130);
        Children.Add(Cards.Card("", "Save as a profile",
            "Saves which screens are on, their arrangement, modes, HDR and color output, so one shortcut brings all of it back. Apply your changes first.",
            Cards.Row(_profileName, _save)));

        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.MouseLeftButtonUp += Canvas_MouseUp;
        _canvas.LostMouseCapture += (_, _) => { if (_drag != null) EndDrag(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Reload(force: false); };
        App.Current2.DisplaysChanged += () => { if (IsVisible && !_dirty && !_busy) Reload(force: true); };
        UpdateBar();
    }

    // ------------------------------------------------------------ state

    void Reload(bool force)
    {
        if (_dirty && !force) { Draw(); return; }
        try { _live = DisplayLayout.Read(); }
        catch (Exception ex) { Log.Write("Layout read failed: " + ex); _live = []; }
        // Screens that are off: draw them at the size a saved profile knows for them, and line them up again.
        int right = _live.Where(x => x.Active).Select(x => x.X + x.BoundsWidth).DefaultIfEmpty(0).Max();
        foreach (var off in _live.Where(x => !x.Active))
        {
            var known = App.Settings.Profiles.SelectMany(p => p.Monitors)
                .FirstOrDefault(m => m.DevicePath.Equals(off.DevicePath, StringComparison.OrdinalIgnoreCase) && m.Width > 0);
            if (known != null) { off.Width = known.Width; off.Height = known.Height; off.Hz = (int)Math.Round(known.RefreshHz); }
            off.X = right; off.Y = 0;
            right += off.BoundsWidth;
        }
        _edit = _live.Select(s => s.Clone()).ToList();
        if (_selected == null || _edit.All(s => s.Key != _selected)) _selected = (_edit.FirstOrDefault(s => s.Primary) ?? _edit.FirstOrDefault())?.Key;
        _dirty = false;
        if (string.IsNullOrWhiteSpace(_profileName.Text)) _profileName.Text = SuggestName();
        Draw();
        BuildDetails();
        UpdateBar();
    }

    string SuggestName()
    {
        var on = _live.Where(s => s.Active).OrderBy(s => s.X).ToList();
        var name = on.Count == 1 ? on[0].Name + " only" : string.Join(" + ", on.Select(s => s.Name));
        return name.Length > 40 ? $"{on.Count} displays" : name;
    }

    void Changed()
    {
        _dirty = true;
        Draw();
        UpdateBar();
    }

    void UpdateBar()
    {
        _apply.IsEnabled = _dirty && !_busy;
        _undo.IsEnabled = _dirty && !_busy;
        _save.IsEnabled = !_dirty && !_busy;
        _status.Text = _busy ? "Applying…" : _dirty ? "Not applied yet" : "";
        _status.SetResourceReference(TextBlock.ForegroundProperty, _dirty ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
    }

    ScreenConfig? Selected => _edit.FirstOrDefault(s => s.Key == _selected);

    // ------------------------------------------------------------ canvas

    void Draw()
    {
        _canvas.Children.Clear();
        if (_edit.Count == 0 || _canvas.ActualWidth < 50) return;
        _minX = _edit.Min(s => s.X); _minY = _edit.Min(s => s.Y);
        int maxX = _edit.Max(s => s.X + s.BoundsWidth), maxY = _edit.Max(s => s.Y + s.BoundsHeight);
        double w = _canvas.ActualWidth, h = _canvas.ActualHeight;
        _k = Math.Min((w - 16) / Math.Max(1, maxX - _minX), (h - 16) / Math.Max(1, maxY - _minY));
        _ox = (w - (maxX - _minX) * _k) / 2;
        _oy = (h - (maxY - _minY) * _k) / 2;

        int n = 1;
        foreach (var s in _edit)
        {
            var tile = Tile(s, n++);
            Canvas.SetLeft(tile, _ox + (s.X - _minX) * _k + 3);
            Canvas.SetTop(tile, _oy + (s.Y - _minY) * _k + 3);
            _canvas.Children.Add(tile);
        }
    }

    Border Tile(ScreenConfig s, int number)
    {
        bool sel = s.Key == _selected;
        var b = new Border
        {
            Width = Math.Max(24, s.BoundsWidth * _k - 6), Height = Math.Max(20, s.BoundsHeight * _k - 6),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(sel ? 3 : 1), Cursor = Cursors.SizeAll,
            Opacity = s.Active ? 1 : 0.45, Tag = s,
        };
        b.SetResourceReference(Border.BackgroundProperty, sel ? "ControlFillColorSecondaryBrush" : "ControlFillColorDefaultBrush");
        b.SetResourceReference(Border.BorderBrushProperty, sel ? "AccentFillColorDefaultBrush" : s.Primary && s.Active ? "AccentFillColorSecondaryBrush" : "ControlStrongFillColorDefaultBrush");
        if (!s.Active) b.BorderBrush = null;

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(6) };
        sp.Children.Add(Txt(number.ToString(), 26, true));
        sp.Children.Add(Txt(s.Name, 13, true));
        sp.Children.Add(Txt(!s.Active ? "Off" : $"{s.Width} × {s.Height} · {s.Hz} Hz · {s.Scale}%", 11, false, true));
        var flags = new List<string>();
        if (s.Active && s.Primary) flags.Add("Main");
        if (s.Active && s.Hdr) flags.Add("HDR");
        if (s.Virtual) flags.Add("Virtual");
        if (flags.Count > 0) sp.Children.Add(Txt(string.Join(" · ", flags), 11, false, true));
        b.Child = new Viewbox { Child = sp, StretchDirection = StretchDirection.DownOnly };

        b.MouseLeftButtonDown += (_, e) =>
        {
            if (_busy) return;
            if (_selected != s.Key) { _selected = s.Key; BuildDetails(); }
            _drag = s;
            _dragStart = e.GetPosition(_canvas);
            _dragX0 = s.X; _dragY0 = s.Y;
            _canvas.CaptureMouse();
            Draw();
            e.Handled = true;
        };
        return b;
    }

    static TextBlock Txt(string s, double size, bool bold, bool secondary = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }

    void Canvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drag == null) return;
        var p = e.GetPosition(_canvas);
        _drag.X = _dragX0 + (int)Math.Round((p.X - _dragStart.X) / _k);
        _drag.Y = _dragY0 + (int)Math.Round((p.Y - _dragStart.Y) / _k);
        // Move only the dragged tile; the scale stays fixed while dragging.
        foreach (var t in _canvas.Children.OfType<Border>())
            if (t.Tag == _drag) { Canvas.SetLeft(t, _ox + (_drag.X - _minX) * _k + 3); Canvas.SetTop(t, _oy + (_drag.Y - _minY) * _k + 3); }
    }

    void Canvas_MouseUp(object sender, MouseButtonEventArgs e) { if (_drag != null) _canvas.ReleaseMouseCapture(); }

    void EndDrag()
    {
        var d = _drag!;
        _drag = null;
        bool moved = d.X != _dragX0 || d.Y != _dragY0;
        if (moved && d.Active) Snap(d);
        if (moved) Changed(); else Draw();
    }

    /// <summary>Like Windows: a screen always touches another one. Puts it at the nearest free spot along an edge, aligning edges that are close.</summary>
    void Snap(ScreenConfig d)
    {
        var others = _edit.Where(o => o != d && o.Active).ToList();
        if (others.Count == 0) return;
        int dw = d.BoundsWidth, dh = d.BoundsHeight;
        int thr = Math.Max(40, Math.Min(dw, dh) / 12);
        (int X, int Y)? best = null;
        double bestDist = double.MaxValue;
        foreach (var o in others)
        {
            int ow = o.BoundsWidth, oh = o.BoundsHeight;
            int cy = Math.Clamp(d.Y, o.Y - dh + 1, o.Y + oh - 1), cx = Math.Clamp(d.X, o.X - dw + 1, o.X + ow - 1);
            var cands = new List<(int X, int Y)>
            {
                (o.X - dw, AlignY(cy, o)), (o.X + ow, AlignY(cy, o)), (AlignX(cx, o), o.Y - dh), (AlignX(cx, o), o.Y + oh),
            };
            foreach (var c in cands)
            {
                if (others.Any(x => Overlaps(c.X, c.Y, dw, dh, x))) continue;
                double dist = Math.Pow(c.X - d.X, 2) + Math.Pow(c.Y - d.Y, 2);
                if (dist < bestDist) { bestDist = dist; best = c; }
            }
        }
        if (best is { } b) { d.X = b.X; d.Y = b.Y; }

        int AlignY(int y, ScreenConfig o)
        {
            if (Math.Abs(y - o.Y) < thr) return o.Y;                                            // tops
            if (Math.Abs(y + dh - (o.Y + o.BoundsHeight)) < thr) return o.Y + o.BoundsHeight - dh;   // bottoms
            if (Math.Abs(y + dh / 2 - (o.Y + o.BoundsHeight / 2)) < thr) return o.Y + (o.BoundsHeight - dh) / 2; // centres
            return y;
        }
        int AlignX(int x, ScreenConfig o)
        {
            if (Math.Abs(x - o.X) < thr) return o.X;
            if (Math.Abs(x + dw - (o.X + o.BoundsWidth)) < thr) return o.X + o.BoundsWidth - dw;
            if (Math.Abs(x + dw / 2 - (o.X + o.BoundsWidth / 2)) < thr) return o.X + (o.BoundsWidth - dw) / 2;
            return x;
        }
    }

    static bool Overlaps(int x, int y, int w, int h, ScreenConfig o) =>
        x < o.X + o.BoundsWidth && o.X < x + w && y < o.Y + o.BoundsHeight && o.Y < y + h;

    /// <summary>Puts a screen that was just turned on next to the others (right of the rightmost one).</summary>
    void PlaceNew(ScreenConfig s)
    {
        var others = _edit.Where(o => o != s && o.Active).ToList();
        if (others.Count == 0) { s.X = 0; s.Y = 0; return; }
        var r = others.OrderByDescending(o => o.X + o.BoundsWidth).First();
        s.X = r.X + r.BoundsWidth; s.Y = r.Y;
        Snap(s);
    }

    // ------------------------------------------------------------ details of the selected screen

    void BuildDetails()
    {
        _details.Children.Clear();
        var s = Selected;
        if (s == null) return;
        int number = _edit.IndexOf(s) + 1;

        var head = new Grid { Margin = new Thickness(2, 18, 0, 8) };
        var title = Cards.Row(new TextBlock { Text = $"{number}. {s.Name}", Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0) });
        if (s.Active && s.Primary) title.Children.Add(Cards.Badge("Main display"));
        if (s.Virtual) title.Children.Add(Cards.Badge("Virtual", accent: false));
        head.Children.Add(title);
        if (s.GpuName.Length > 0)
        {
            var gpu = Cards.Desc(s.GpuName, 0);
            gpu.HorizontalAlignment = HorizontalAlignment.Right;
            gpu.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(gpu);
        }
        _details.Children.Add(head);

        _details.Children.Add(Cards.Card(Osd.Display, "Use this screen",
            s.Active ? "Turn it off to leave it dark (the desktop isn't extended to it)." : "It's connected but off. Turn it on, then press Apply.",
            Cards.Toggle(s.Active, on =>
            {
                if (!on && _edit.Count(x => x.Active) == 1) { Osd.Show("At least one screen has to stay on", Osd.Error); BuildDetails(); return; }
                s.Active = on;
                if (on) PlaceNew(s);
                if (!on && s.Primary) { s.Primary = false; var next = _edit.FirstOrDefault(x => x.Active); if (next != null) next.Primary = true; }
                if (on && !_edit.Any(x => x.Active && x.Primary)) s.Primary = true;
                Changed(); BuildDetails();
            })));
        if (!s.Active) return;

        var main = Cards.Toggle(s.Primary, on =>
        {
            if (!on) { BuildDetails(); return; }   // pick another screen to move "main" away
            foreach (var x in _edit) x.Primary = x == s;
            Changed(); BuildDetails();
        });
        main.IsEnabled = !s.Primary;
        _details.Children.Add(Cards.Card("", "Make this my main display",
            "Apps open here first, and it holds the taskbar's clock and tray.", main));

        // Resolution / refresh / orientation
        var sizes = s.Modes.Select(m => (m.Width, m.Height)).Distinct().ToList();
        if (sizes.Count == 0) sizes.Add((s.Width, s.Height));
        var native = sizes.First();
        var res = Cards.Combo(sizes.Select(z => ($"{z.Width} × {z.Height}{(z == native ? " (native)" : "")}", z)), (s.Width, s.Height), z =>
        {
            s.Width = z.Width; s.Height = z.Height;
            var hzs = HzFor(s);
            if (!hzs.Contains(s.Hz)) s.Hz = hzs.FirstOrDefault();
            Changed(); BuildDetails();
        }, 200);
        var hz = Cards.Combo(HzFor(s).Select(h => ($"{h} Hz", h)), s.Hz, h => { s.Hz = h; Changed(); }, 110);
        hz.Margin = new Thickness(8, 0, 0, 0);
        _details.Children.Add(Cards.Card("", "Resolution and refresh rate", null, Cards.Row(res, hz)));

        var orient = Cards.Combo(new[] { ("Landscape", 0), ("Portrait", 1), ("Landscape (flipped)", 2), ("Portrait (flipped)", 3) }, s.Orientation, o =>
        {
            s.Orientation = o; Snap(s); Changed();
        }, 200);
        _details.Children.Add(Cards.Card("", "Orientation", null, orient));

        var scales = Native.DpiScale.Steps.Where(x => x <= Math.Max(s.ScaleMax, s.Scale)).ToList();
        var scale = Cards.Combo(scales.Select(x => ($"{x}%{(x == s.ScaleRecommended ? " (recommended)" : "")}", x)), s.Scale, x => { s.Scale = x; Changed(); }, 200);
        _details.Children.Add(Cards.Card("", "Scale", "Size of text, apps and other items on this screen.", scale));

        if (s.HdrSupported)
            _details.Children.Add(Cards.Card(Osd.Hdr, "HDR", "Windows' \"Use HDR\". For HDR only in games, use the Games & HDR page instead.",
                Cards.Toggle(s.Hdr, on => { s.Hdr = on; Changed(); })));

        BuildColor(s);
    }

    List<int> HzFor(ScreenConfig s)
    {
        var list = s.Modes.Where(m => m.Width == s.Width && m.Height == s.Height).Select(m => m.Hz).Distinct().OrderByDescending(h => h).ToList();
        if (list.Count == 0 && s.Hz > 0) list.Add(s.Hz);
        return list;
    }

    void BuildColor(ScreenConfig s)
    {
        _details.Children.Add(Cards.Header("Color output"));
        string now = s.Signal != null ? $"Windows reports {s.Signal} right now." : "";
        if (s.ColorCaps is not { } caps)
        {
            _details.Children.Add(Cards.Card("", "Bit depth, format and range", $"{s.ColorWhyNot} {now}".Trim()));
            return;
        }

        var c = s.Color;
        var formats = new List<(string, ColorFormat)>();
        if (caps.CanAuto) formats.Add(("Automatic (driver picks)", ColorFormat.Auto));
        formats.AddRange(caps.Formats.Select(f => (ColorControl.Label(f), f)));
        var ranges = new List<(string, ColorRange)>();
        if (caps.CanAuto) ranges.Add(("Automatic", ColorRange.Auto));
        ranges.AddRange(caps.Ranges.Select(r => (ColorControl.Label(r), r)));
        var depths = new List<(string, ColorDepth)>();
        if (caps.CanAuto) depths.Add(("Automatic", ColorDepth.Auto));
        depths.AddRange(caps.Depths.Select(d => (ColorControl.Label(d), d)));

        var fBox = Cards.Combo(formats, c.Format, f => { c.Format = f; if (f == ColorFormat.Auto) { c.Range = ColorRange.Auto; c.Depth = ColorDepth.Auto; } else FillAuto(c, s); Changed(); BuildDetails(); }, 220);
        var rBox = Cards.Combo(ranges, c.Range, r => { c.Range = r; FillAuto(c, s); Changed(); BuildDetails(); }, 220);
        var dBox = Cards.Combo(depths, c.Depth, d => { c.Depth = d; FillAuto(c, s); Changed(); BuildDetails(); }, 220);
        rBox.IsEnabled = c.Format is ColorFormat.Rgb or ColorFormat.Auto;

        _details.Children.Add(Cards.Card("", "Output color format",
            $"Set through the {caps.Vendor} driver, like its control panel. RGB is best for a PC monitor; YCbCr 4:2:2/4:2:0 frees bandwidth for higher refresh rates on HDMI TVs. {now}".Trim(), fBox));
        _details.Children.Add(Cards.Card("", "Output dynamic range",
            "Full for PC monitors. Limited only for TVs that expect it; a mismatch looks washed out (or crushes shadows).", rBox));
        _details.Children.Add(Cards.Card("", "Output color depth",
            "10-bit gives smoother gradients, especially in HDR. If a depth isn't offered at this refresh rate, the cable or port is out of bandwidth.", dBox));
    }

    /// <summary>Choosing one color field by hand means the driver stops picking: fill the others with what it sends now.</summary>
    static void FillAuto(ColorSetting c, ScreenConfig s)
    {
        var now = s.ColorNow;
        if (c.Format == ColorFormat.Auto) c.Format = now?.Format is { } f && f != ColorFormat.Auto ? f : ColorFormat.Rgb;
        if (c.Range == ColorRange.Auto) c.Range = now?.Range is { } r && r != ColorRange.Auto ? r : ColorRange.Full;
        if (c.Depth == ColorDepth.Auto) c.Depth = now?.Depth is { } d && d != ColorDepth.Auto ? d : ColorDepth.Bpc8;
    }

    // ------------------------------------------------------------ actions

    async Task Apply()
    {
        if (!_dirty || _busy) return;
        _busy = true;
        UpdateBar();
        try
        {
            var want = _edit.Select(s => s.Clone()).ToList();
            var before = _live.Select(s => s.Clone()).ToList();
            await App.Current2.ApplyLayout(want, before);
        }
        finally
        {
            _busy = false;
            _dirty = false;
            await Task.Delay(500);
            Reload(force: true);
        }
    }

    void SaveProfile()
    {
        var name = _profileName.Text.Trim();
        if (name.Length == 0) name = SuggestName();
        App.Current2.SaveCurrentAsProfile(name);
        _profileName.Text = "";
        Osd.Show($"Saved \"{name}\"", Osd.Check);
    }

    void Identify()
    {
        int n = 1;
        foreach (var s in _edit)
        {
            int number = n++;
            if (!s.Active || s.Gdi == null) continue;
            var mon = Monitors.Enumerate().FirstOrDefault(m => m.GdiName.Equals(s.Gdi, StringComparison.OrdinalIgnoreCase));
            if (mon == null) continue;
            var label = new TextBlock { Text = number.ToString(), FontSize = 120, FontWeight = FontWeights.SemiBold, Margin = new Thickness(48, 8, 48, 8), HorizontalAlignment = HorizontalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var name = Cards.Desc(s.Name, 0);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 0, 0, 16);
            var panel = new StackPanel();
            panel.Children.Add(label);
            panel.Children.Add(name);
            var border = new Border { Child = panel, BorderThickness = new Thickness(2) };
            border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            var w = new Window { Content = border, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, Topmost = true, ShowActivated = false };
            var center = new POINT((mon.Bounds.Left + mon.Bounds.Right) / 2, (mon.Bounds.Top + mon.Bounds.Bottom) / 2);
            Popup.ShowAt(w, center, (_, b, ww, hh) => new POINT(b.Left + (b.Width - ww) / 2, b.Top + (b.Height - hh) / 2), activate: false);
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += (_, _) => { t.Stop(); w.Close(); };
            t.Start();
        }
    }
}
