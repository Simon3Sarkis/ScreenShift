using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenShift.Core.HdrTuning;

namespace ScreenShift.UI;

/// <summary>Live PQ EOTF curve graph: shows reference diagonal vs tuned output, SDR white, peak nits, and hover nits readout.</summary>
public sealed class HdrCurveGraph : FrameworkElement
{
    HdrTune _tune = new();
    double _sdrWhite = 200, _peak = 1000, _min;
    bool _sdrCurve = true;
    double? _hoverX;

    public HdrCurveGraph()
    {
        Height = 148;
        Margin = new Thickness(0, 8, 0, 6);
        ClipToBounds = true;
        MouseMove += (_, e) => { _hoverX = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { _hoverX = null; InvalidateVisual(); };
    }

    public void Update(HdrTune tune, double sdrWhite, double peak, double minNits, bool sdrCurve)
    {
        _tune = tune;
        _sdrWhite = sdrWhite > 0 ? sdrWhite : 200;
        _peak = peak > 0 ? peak : 1000;
        _min = minNits;
        _sdrCurve = sdrCurve;
        InvalidateVisual();
    }

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 40) return;

        const double padL = 8, padR = 8, padT = 8, padB = 20;
        double gw = w - padL - padR, gh = h - padT - padB;
        var rect = new Rect(padL, padT, gw, gh);

        var bg = Res("CardBackgroundFillColorSecondaryBrush", new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)));
        var border = Res("ControlStrokeColorDefaultBrush", Brushes.Gray);
        var subtle = Res("TextFillColorTertiaryBrush", Brushes.Gray);
        var textBrush = Res("TextFillColorSecondaryBrush", Brushes.LightGray);
        var accent = Res("AccentFillColorDefaultBrush", Brushes.DeepSkyBlue);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        dc.DrawRoundedRectangle(bg, new Pen(border, 1), rect, 6, 6);

        double X(double pq) => padL + Math.Clamp(pq, 0, 1) * gw;
        double Y(double pq) => padT + (1 - Math.Clamp(pq, 0, 1)) * gh;

        // Subtle gridlines at 25/50/75% PQ
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)), 1);
        foreach (double g in new[] { 0.25, 0.5, 0.75 })
        {
            dc.DrawLine(gridPen, new Point(X(g), padT), new Point(X(g), padT + gh));
            dc.DrawLine(gridPen, new Point(padL, Y(g)), new Point(padL + gw, Y(g)));
        }

        // Reference diagonal (untouched PQ)
        var refPen = new Pen(subtle, 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(refPen, new Point(X(0), Y(0)), new Point(X(1), Y(1)));

        // SDR white and Peak nits markers
        void Marker(double nits, string label, bool horizontal = false)
        {
            double pq = HdrCurve.NitsToPq(nits);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(95, 160, 160, 160)), 1) { DashStyle = DashStyles.Dot };
            double x = X(pq);
            dc.DrawLine(pen, new Point(x, padT), new Point(x, padT + gh));
            if (horizontal) dc.DrawLine(pen, new Point(padL, Y(pq)), new Point(padL + gw, Y(pq)));
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 10, textBrush, dpi);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, padL, padL + gw - ft.Width), padT + gh + 3));
        }

        Marker(_sdrWhite, $"SDR {_sdrWhite:0}");
        if (_peak > _sdrWhite * 1.15 && _peak < 9500) Marker(_peak, $"Peak {_peak:0}", horizontal: true);

        // Axis ends
        var f0 = new FormattedText("0", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 10, subtle, dpi);
        var fMax = new FormattedText("10k nits", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 10, subtle, dpi);
        dc.DrawText(f0, new Point(padL, padT + gh + 3));
        dc.DrawText(fMax, new Point(padL + gw - fMax.Width, padT + gh + 3));

        // Live tuned EOTF curve
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            const int N = 160;
            for (int i = 0; i <= N; i++)
            {
                double inPq = i / (double)N;
                double outNits = HdrCurve.Tone(HdrCurve.PqToNits(inPq), _tune, _sdrWhite, _peak, _sdrCurve, _min);
                double outPq = HdrCurve.NitsToPq(outNits);
                var pt = new Point(X(inPq), Y(outPq));
                if (i == 0) ctx.BeginFigure(pt, false, false);
                else ctx.LineTo(pt, true, false);
            }
        }
        geom.Freeze();
        dc.DrawGeometry(null, new Pen(accent, 2.2), geom);

        // Hover readout: input nits -> output nits
        if (_hoverX is double hx && hx >= padL && hx <= padL + gw)
        {
            double inPq = (hx - padL) / gw;
            double inNits = HdrCurve.PqToNits(inPq);
            double outNits = HdrCurve.Tone(inNits, _tune, _sdrWhite, _peak, _sdrCurve, _min);
            double outPq = HdrCurve.NitsToPq(outNits);
            dc.DrawLine(new Pen(subtle, 1), new Point(hx, padT), new Point(hx, padT + gh));
            dc.DrawEllipse(accent, null, new Point(hx, Y(outPq)), 4, 4);

            string Fmt(double n) => n < 1 ? $"{n:0.000}" : n < 100 ? $"{n:0.0}" : $"{n:0}";
            var readout = new FormattedText($"{Fmt(inNits)} → {Fmt(outNits)} nits", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, textBrush, dpi);
            double rx = hx + 8 + readout.Width > padL + gw ? hx - readout.Width - 8 : hx + 8;
            dc.DrawText(readout, new Point(Math.Max(padL + 4, rx), padT + 4));
        }
        else
        {
            var hint = new FormattedText("PQ input → output (hover to inspect)", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 10.5, subtle, dpi);
            dc.DrawText(hint, new Point(padL + 8, padT + 5));
        }
    }
}
