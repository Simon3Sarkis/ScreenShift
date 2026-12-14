namespace ScreenShift.Core.HdrTuning;

public enum SdrGamma { Windows = 0, Gamma22 = 1, Gamma24 = 2, Bt1886 = 3 }

/// <summary>A named HDR picture look (without screen-specific brightness limits or installed profile state).</summary>
public sealed class HdrLookPreset
{
    public string Name { get; set; } = "";
    public SdrGamma Gamma { get; set; } = SdrGamma.Gamma22;
    public bool GammaInGames { get; set; }
    public bool PauseInVideo { get; set; } = true;
    public int BlackFloor { get; set; }
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public int Shadows { get; set; }
    public int Highlights { get; set; }
    public int Saturation { get; set; }
    public int Temperature { get; set; }
    public int Tint { get; set; }
    public int RedGain { get; set; }
    public int GreenGain { get; set; }
    public int BlueGain { get; set; }
    public int RollOff { get; set; }
    public bool SoftClipPeak { get; set; } = true;

    public HdrLookPreset Clone() => (HdrLookPreset)MemberwiseClone();
}

/// <summary>Built-in starting looks for common OLED / HDR setups.</summary>
public static class HdrPresets
{
    public static readonly HdrLookPreset[] BuiltIn =
    [
        new() { Name = "Accurate desktop (Gamma 2.2)", Gamma = SdrGamma.Gamma22 },
        new() { Name = "Dark room (Gamma 2.4)", Gamma = SdrGamma.Gamma24 },
        new() { Name = "Protect near-black (BT.1886)", Gamma = SdrGamma.Bt1886 },
        new() { Name = "Raised-black game fix", Gamma = SdrGamma.Gamma22, BlackFloor = 24, Shadows = -8 },
        new() { Name = "Vivid gaming", Gamma = SdrGamma.Gamma22, Contrast = 14, Saturation = 15, Highlights = 12 },
        new() { Name = "Reference (neutral)", Gamma = SdrGamma.Windows, SoftClipPeak = false },
    ];
}

/// <summary>How one screen's HDR picture is tuned. Sliders run from -100 to 100, 0 = leave it alone.</summary>
public sealed class HdrTune
{
    public string DevicePath { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }

    /// <summary>Curve for normal (SDR) content in HDR mode. Windows shows it with the sRGB curve, which lifts shadows on screens and content made for gamma 2.2.</summary>
    public SdrGamma Gamma { get; set; } = SdrGamma.Gamma22;
    /// <summary>Keep the SDR curve while a game from the list runs. Off by default: it would also darken the game's shadows.</summary>
    public bool GammaInGames { get; set; }
    /// <summary>Pause the SDR curve while a fullscreen video player or HDR movie is running so HDR shadows aren't darkened.</summary>
    public bool PauseInVideo { get; set; } = true;

    /// <summary>Raised-black subtraction (0..100, mapped quadratically up to 0.50 nits). 0 = off.</summary>
    public int BlackFloor { get; set; }
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public int Shadows { get; set; }
    public int Highlights { get; set; }
    public int Saturation { get; set; }
    public int Temperature { get; set; }
    public int Tint { get; set; }
    /// <summary>Fine per-channel RGB balance (-50 to 50) for removing panel green/magenta tint.</summary>
    public int RedGain { get; set; }
    public int GreenGain { get; set; }
    public int BlueGain { get; set; }
    /// <summary>Brightest level games send, in nits: everything up to it is squeezed into what the screen can show. 0 = off.</summary>
    public int RollOff { get; set; }
    /// <summary>When Brightness or Highlights push bright tones past the screen's peak, roll them off smoothly instead of clipping hard.</summary>
    public bool SoftClipPeak { get; set; } = true;

    /// <summary>What the screen can do, in nits. Reported to games. 0 = not measured, use what Windows knows.</summary>
    public double PeakNits { get; set; }
    public double FullFrameNits { get; set; }
    public double MinNits { get; set; }

    /// <summary>Optional SDR-mode wide-gamut clamp to sRGB via an SDR MHC2 profile.</summary>
    public bool SdrClamp { get; set; }
    public string? SdrClampBaseProfile { get; set; }
    public string? SdrClampInstalledProfile { get; set; }

    /// <summary>Name of the last applied look preset, if unchanged.</summary>
    public string? ActivePreset { get; set; }

    /// <summary>Profile that was active before ScreenShift's, to build on and to put back. Null = there was none.</summary>
    public string? BaseProfile { get; set; }
    /// <summary>ScreenShift's profile that is installed now.</summary>
    public string? InstalledProfile { get; set; }

    public HdrTune Clone() => (HdrTune)MemberwiseClone();

    public void ResetLook()
    {
        Gamma = SdrGamma.Gamma22; GammaInGames = false; PauseInVideo = true;
        BlackFloor = Brightness = Contrast = Shadows = Highlights = Saturation = Temperature = Tint = RedGain = GreenGain = BlueGain = RollOff = 0;
        SoftClipPeak = true;
        ActivePreset = null;
    }

    public void ApplyLook(HdrLookPreset p)
    {
        Gamma = p.Gamma; GammaInGames = p.GammaInGames; PauseInVideo = p.PauseInVideo;
        BlackFloor = p.BlackFloor; Brightness = p.Brightness; Contrast = p.Contrast;
        Shadows = p.Shadows; Highlights = p.Highlights; Saturation = p.Saturation;
        Temperature = p.Temperature; Tint = p.Tint;
        RedGain = p.RedGain; GreenGain = p.GreenGain; BlueGain = p.BlueGain;
        RollOff = p.RollOff; SoftClipPeak = p.SoftClipPeak;
        ActivePreset = p.Name;
    }

    public HdrLookPreset CaptureLook(string name) => new()
    {
        Name = name, Gamma = Gamma, GammaInGames = GammaInGames, PauseInVideo = PauseInVideo,
        BlackFloor = BlackFloor, Brightness = Brightness, Contrast = Contrast,
        Shadows = Shadows, Highlights = Highlights, Saturation = Saturation,
        Temperature = Temperature, Tint = Tint, RedGain = RedGain, GreenGain = GreenGain, BlueGain = BlueGain,
        RollOff = RollOff, SoftClipPeak = SoftClipPeak,
    };

    /// <summary>Returns a temporary copy with <paramref name="preset"/> overlaid, keeping this screen's calibration limits and base profile.</summary>
    public HdrTune WithPreset(HdrLookPreset preset)
    {
        var copy = Clone();
        copy.ApplyLook(preset);
        return copy;
    }
}

/// <summary>The maths behind HDR tuning: works on light in nits, per colour channel, in the order SDR curve, black floor, contrast, shadows, highlights, brightness, roll-off.</summary>
public static class HdrCurve
{
    // SMPTE ST.2084 (PQ), the curve of the HDR10 signal
    const double M1 = 2610.0 / 16384, M2 = 2523.0 / 4096 * 128, C1 = 3424.0 / 4096, C2 = 2413.0 / 4096 * 32, C3 = 2392.0 / 4096 * 32;

    public static double PqToNits(double v)
    {
        double p = Math.Pow(Math.Clamp(v, 0, 1), 1 / M2);
        return 10000 * Math.Pow(Math.Max(p - C1, 0) / (C2 - C3 * p), 1 / M1);
    }

    public static double NitsToPq(double nits)
    {
        double y = Math.Pow(Math.Clamp(nits, 0, 10000) / 10000, M1);
        return Math.Pow((C1 + C2 * y) / (1 + C3 * y), M2);
    }

    /// <summary>Converts the 0..100 BlackFloor slider into nits (quadratic up to 0.50 nits for fine near-black control).</summary>
    public static double BlackFloorNits(int slider)
    {
        double x = Math.Clamp(slider, 0, 100) / 100.0;
        return 0.5 * x * x;
    }

    static double SrgbEncode(double l) => l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;

    static double Bt1886(double v, double minNits, double whiteNits)
    {
        // Use a gentle 0.002 nit floor when minNits is 0 (OLED) so 0.5%-2% near-black detail isn't crushed.
        double lb = Math.Clamp(minNits > 0 ? minNits : 0.002, 0.0005, whiteNits * 0.05);
        double g = 2.4, lw1 = Math.Pow(whiteNits, 1 / g), lb1 = Math.Pow(lb, 1 / g);
        double a = Math.Pow(lw1 - lb1, g), b = lb1 / (lw1 - lb1);
        double raw = a * Math.Pow(Math.Max(v + b, 0), g);
        // Anchor exact black (v=0) to 0 so OLED pixels stay truly off for pure black.
        double floor = a * Math.Pow(b, g);
        return Math.Max(0, (raw - floor) * (whiteNits / Math.Max(whiteNits - floor, 1e-6)));
    }

    static double ToneCore(double nits, HdrTune t, double sdrWhite, double minNits, bool sdrCurve)
    {
        if (nits <= 0) return 0;
        double l = nits;

        // Windows decoded SDR content with the sRGB curve. Undo that and use a target gamma up to SDR white,
        // with a smooth blend over the top 5% so the slope never jumps abruptly at sdrWhite.
        if (sdrCurve && t.Gamma != SdrGamma.Windows && l < sdrWhite)
        {
            double v = SrgbEncode(l / sdrWhite);
            double lg = t.Gamma switch
            {
                SdrGamma.Gamma24 => sdrWhite * Math.Pow(v, 2.4),
                SdrGamma.Bt1886 => Bt1886(v, minNits, sdrWhite),
                _ => sdrWhite * Math.Pow(v, 2.2),
            };
            double blendStart = sdrWhite * 0.95;
            if (l > blendStart)
            {
                double f = (l - blendStart) / (sdrWhite - blendStart);
                double w = f * f * (3 - 2 * f);
                l = lg + (l - lg) * w;
            }
            else l = lg;
        }

        // Raised-black subtraction: maps <= bf to pure 0 and smoothly rejoins identity above ~4*bf (strictly monotone).
        if (t.BlackFloor > 0)
        {
            double bf = BlackFloorNits(t.BlackFloor);
            if (l <= bf) return 0;
            double d = l - bf;
            l = d + bf * (d / (d + 3 * bf));
        }

        double mid = 0.18 * sdrWhite, u = Math.Log2(Math.Max(l, 1e-7) / mid), whiteStops = Math.Log2(1 / 0.18);

        // Smooth S-curve contrast centered on mid-grey, tapering cleanly away in deep shadows and HDR highlights.
        if (t.Contrast != 0)
        {
            double k = Math.Pow(2, t.Contrast * 0.003) - 1;
            const double sigma = 2.5;
            u += k * u * Math.Exp(-(u * u) / (2 * sigma * sigma));
        }
        if (t.Shadows != 0 && u < 0)
        {
            double x = -u / 3;                                  // strongest 3 stops below mid grey, fades out towards black
            u += t.Shadows * 0.008 * x * Math.Exp(1 - x);
        }
        if (t.Highlights != 0 && u > whiteStops) u += (u - whiteStops) * t.Highlights * 0.004;
        if (t.Brightness != 0) u += t.Brightness * 0.01;        // up to one stop either way
        return mid * Math.Pow(2, u);
    }

    /// <summary>Output light for input light. <paramref name="sdrWhite"/> is how bright Windows shows SDR white, <paramref name="peak"/> what the screen can reach.</summary>
    public static double Tone(double nits, HdrTune t, double sdrWhite, double peak, bool sdrCurve, double minNits = 0)
    {
        if (nits <= 0) return 0;
        double l = ToneCore(nits, t, sdrWhite, minNits, sdrCurve);
        if (l <= 0) return 0;

        if (t.RollOff > 0 && peak > 0 && t.RollOff > peak)
        {
            l = RollOff(l, t.RollOff, peak);
        }
        else if (t.SoftClipPeak && peak > 0 && (t.Brightness > 0 || t.Highlights > 0))
        {
            // Prevent Brightness / Highlights boosts from hard-clipping specular highlights at PeakNits.
            double pushedPeak = ToneCore(peak, t, sdrWhite, minNits, sdrCurve);
            if (pushedPeak > peak * 1.005) l = RollOff(l, pushedPeak, peak);
        }
        return Math.Clamp(l, 0, 10000);
    }

    /// <summary>ITU-R BT.2390 highlight roll-off: leaves dark and mid tones alone and bends highlights so <paramref name="source"/> nits land on <paramref name="target"/>.</summary>
    public static double RollOff(double nits, double source, double target)
    {
        double top = NitsToPq(source), e = Math.Min(NitsToPq(nits) / top, 1), max = NitsToPq(target) / top;
        double knee = Math.Max(1.5 * max - 0.5, 0);
        if (e > knee)
        {
            double s = (e - knee) / (1 - knee), s2 = s * s, s3 = s2 * s;
            e = (2 * s3 - 3 * s2 + 1) * knee + (s3 - 2 * s2 + s) * (1 - knee) + (-2 * s3 + 3 * s2) * max;
        }
        return PqToNits(e * top);
    }

    /// <summary>The lookup table for the HDR10 signal: <paramref name="size"/> values from 0 to 1, never decreasing.</summary>
    public static double[] Lut(HdrTune t, double sdrWhite, double peak, bool sdrCurve, int size = 4096, double minNits = 0)
    {
        var lut = new double[size];
        double last = 0;
        for (int i = 0; i < size; i++)
        {
            double v = NitsToPq(Tone(PqToNits(i / (double)(size - 1)), t, sdrWhite, peak, sdrCurve, minNits));
            lut[i] = last = i == 0 ? 0 : Math.Max(last, v);
        }
        return lut;
    }

    // ------------------------------------------------------------ colour (3x3, row by row, for column vectors)

    static readonly double[] Rgb2020ToXyz =
    [
        0.6369580, 0.1446169, 0.1688810,
        0.2627002, 0.6779981, 0.0593017,
        0.0000000, 0.0280727, 1.0609851,
    ];

    static readonly double[] Bradford =
    [
         0.8951,  0.2664, -0.1614,
        -0.7502,  1.7135,  0.0367,
         0.0389, -0.0685,  1.0296,
    ];

    /// <summary>Correlated colour temperature (Kelvin) corresponding to the Temperature slider (-100..100, 0 = 6500K D65).</summary>
    public static int KelvinFor(int temperature)
    {
        // Map smoothly in reciprocal megakelvin (mired) so perceptual warmth steps are uniform: +100 ≈ 4800K, 0 = 6500K, -100 ≈ 10000K.
        double mired = 1e6 / 6500.0 + temperature * 0.54;
        return (int)Math.Round(Math.Clamp(1e6 / mired, 4000, 12000));
    }

    /// <summary>CIE D-illuminant xy chromaticity for a correlated colour temperature in Kelvin (4000K..12000K).</summary>
    static (double X, double Y) DaylightXy(double kelvin)
    {
        double t = Math.Clamp(kelvin, 4000, 12000);
        double x = t <= 7000
            ? -4.6070e9 / (t * t * t) + 2.9678e6 / (t * t) + 0.09911e3 / t + 0.244063
            : -2.0064e9 / (t * t * t) + 1.9018e6 / (t * t) + 0.24748e3 / t + 0.237040;
        double y = -3.000 * x * x + 2.870 * x - 0.275;
        return (x, y);
    }

    static double[] Apply3(double[] m, double[] v) =>
        [m[0] * v[0] + m[1] * v[1] + m[2] * v[2], m[3] * v[0] + m[4] * v[1] + m[5] * v[2], m[6] * v[0] + m[7] * v[1] + m[8] * v[2]];

    /// <summary>Saturation, Bradford white-point adaptation (Temperature/Tint), and fine RGB gain as an XYZ-to-XYZ matrix.</summary>
    public static double[] Matrix(HdrTune t)
    {
        if (t.Saturation == 0 && t.Temperature == 0 && t.Tint == 0 && t.RedGain == 0 && t.GreenGain == 0 && t.BlueGain == 0)
            return [1, 0, 0, 0, 1, 0, 0, 0, 1];

        double s = 1 + t.Saturation * (t.Saturation > 0 ? 0.006 : 0.01);
        double r = Rgb2020ToXyz[3], g = Rgb2020ToXyz[4], b = Rgb2020ToXyz[5];
        double[] sat =
        [
            s + (1 - s) * r, (1 - s) * g, (1 - s) * b,
            (1 - s) * r, s + (1 - s) * g, (1 - s) * b,
            (1 - s) * r, (1 - s) * g, s + (1 - s) * b,
        ];

        // Fine per-channel RGB gain (normalized so peak white never clips)
        double[] rgbGain = [1 + t.RedGain * 0.004, 1 + t.GreenGain * 0.004, 1 + t.BlueGain * 0.004];
        double gMax = rgbGain.Max();
        double[] wbRgb = [rgbGain[0] / gMax, 0, 0, 0, rgbGain[1] / gMax, 0, 0, 0, rgbGain[2] / gMax];
        var mXyz = Multiply(Rgb2020ToXyz, Multiply(wbRgb, Multiply(sat, Invert(Rgb2020ToXyz))));

        // Bradford chromatic adaptation for Temperature (Kelvin) and Tint (green/magenta)
        if (t.Temperature != 0 || t.Tint != 0)
        {
            var (x0, y0) = DaylightXy(6500);
            var (xt, yt) = DaylightXy(KelvinFor(t.Temperature));
            // Tint shifts perpendicular to daylight locus (positive = greener, negative = more magenta)
            yt = Math.Clamp(yt + t.Tint * 0.00025, 0.20, 0.45);
            double[] wSrc = [x0 / y0, 1, (1 - x0 - y0) / y0];
            double[] wDst = [xt / yt, 1, (1 - xt - yt) / yt];
            var cSrc = Apply3(Bradford, wSrc);
            var cDst = Apply3(Bradford, wDst);
            double[] cone = [cDst[0] / cSrc[0], cDst[1] / cSrc[1], cDst[2] / cSrc[2]];
            double top = cone.Max();
            double[] scale = [cone[0] / top, 0, 0, 0, cone[1] / top, 0, 0, 0, cone[2] / top];
            var cat = Multiply(Invert(Bradford), Multiply(scale, Bradford));
            mXyz = Multiply(cat, mXyz);
        }

        return mXyz;
    }

    public static double[] Multiply(double[] a, double[] b)
    {
        var m = new double[9];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                for (int k = 0; k < 3; k++) m[r * 3 + c] += a[r * 3 + k] * b[k * 3 + c];
        return m;
    }

    public static double[] Invert(double[] m)
    {
        double a = m[4] * m[8] - m[5] * m[7], b = m[5] * m[6] - m[3] * m[8], c = m[3] * m[7] - m[4] * m[6];
        double d = m[0] * a + m[1] * b + m[2] * c;
        return
        [
            a / d, (m[2] * m[7] - m[1] * m[8]) / d, (m[1] * m[5] - m[2] * m[4]) / d,
            b / d, (m[0] * m[8] - m[2] * m[6]) / d, (m[2] * m[3] - m[0] * m[5]) / d,
            c / d, (m[1] * m[6] - m[0] * m[7]) / d, (m[0] * m[4] - m[1] * m[3]) / d,
        ];
    }
}
