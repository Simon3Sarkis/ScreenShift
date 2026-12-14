namespace ScreenShift.Core.HdrTuning;

public enum SdrGamma { Windows = 0, Gamma22 = 1, Gamma24 = 2 }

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

    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public int Shadows { get; set; }
    public int Highlights { get; set; }
    public int Saturation { get; set; }
    public int Temperature { get; set; }
    public int Tint { get; set; }
    /// <summary>Brightest level games send, in nits: everything up to it is squeezed into what the screen can show. 0 = off.</summary>
    public int RollOff { get; set; }

    /// <summary>What the screen can do, in nits. Reported to games. 0 = not measured, use what Windows knows.</summary>
    public double PeakNits { get; set; }
    public double FullFrameNits { get; set; }
    public double MinNits { get; set; }

    /// <summary>Profile that was active before ScreenShift's, to build on and to put back. Null = there was none.</summary>
    public string? BaseProfile { get; set; }
    /// <summary>ScreenShift's profile that is installed now.</summary>
    public string? InstalledProfile { get; set; }

    public HdrTune Clone() => (HdrTune)MemberwiseClone();

    public void ResetLook()
    {
        Gamma = SdrGamma.Gamma22; GammaInGames = false;
        Brightness = Contrast = Shadows = Highlights = Saturation = Temperature = Tint = RollOff = 0;
    }
}

/// <summary>The maths behind HDR tuning: works on light in nits, per colour channel, in the order SDR curve, contrast, shadows, highlights, brightness, roll-off.</summary>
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

    static double SrgbEncode(double l) => l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;

    /// <summary>Output light for input light. <paramref name="sdrWhite"/> is how bright Windows shows SDR white, <paramref name="peak"/> what the screen can reach.</summary>
    public static double Tone(double nits, HdrTune t, double sdrWhite, double peak, bool sdrCurve)
    {
        if (nits <= 0) return 0;
        double l = nits;

        // Windows decoded SDR content with the sRGB curve. Undo that and use a plain gamma curve, up to SDR white.
        if (sdrCurve && t.Gamma != SdrGamma.Windows && l < sdrWhite)
            l = sdrWhite * Math.Pow(SrgbEncode(l / sdrWhite), t.Gamma == SdrGamma.Gamma24 ? 2.4 : 2.2);

        double mid = 0.18 * sdrWhite, u = Math.Log2(Math.Max(l, 1e-7) / mid), whiteStops = Math.Log2(1 / 0.18);

        if (t.Contrast != 0) u += (Math.Pow(2, t.Contrast * 0.003) - 1) * Math.Clamp(u, -6, whiteStops);
        if (t.Shadows != 0 && u < 0)
        {
            double x = -u / 3;                                  // strongest 3 stops below mid grey, fades out towards black
            u += t.Shadows * 0.008 * x * Math.Exp(1 - x);
        }
        if (t.Highlights != 0 && u > whiteStops) u += (u - whiteStops) * t.Highlights * 0.004;
        if (t.Brightness != 0) u += t.Brightness * 0.01;        // up to one stop either way
        l = mid * Math.Pow(2, u);

        if (t.RollOff > 0 && peak > 0 && t.RollOff > peak) l = RollOff(l, t.RollOff, peak);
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
    public static double[] Lut(HdrTune t, double sdrWhite, double peak, bool sdrCurve, int size = 4096)
    {
        var lut = new double[size];
        double last = 0;
        for (int i = 0; i < size; i++)
        {
            double v = NitsToPq(Tone(PqToNits(i / (double)(size - 1)), t, sdrWhite, peak, sdrCurve));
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

    /// <summary>Saturation and white balance as the XYZ-to-XYZ matrix the calibration format wants.</summary>
    public static double[] Matrix(HdrTune t)
    {
        double s = 1 + t.Saturation * (t.Saturation > 0 ? 0.006 : 0.01);
        double r = Rgb2020ToXyz[3], g = Rgb2020ToXyz[4], b = Rgb2020ToXyz[5];
        double[] sat = [s + (1 - s) * r, (1 - s) * g, (1 - s) * b, (1 - s) * r, s + (1 - s) * g, (1 - s) * b, (1 - s) * r, (1 - s) * g, s + (1 - s) * b];

        double warm = t.Temperature * 0.0015, green = t.Tint * 0.001;   // positive = warmer / greener
        double[] gain = [1 + warm - green / 2, 1 + green, 1 - warm - green / 2];
        double top = gain.Max();                                        // only ever lower a channel, so white never clips
        double[] wb = [gain[0] / top, 0, 0, 0, gain[1] / top, 0, 0, 0, gain[2] / top];
        return Multiply(Rgb2020ToXyz, Multiply(wb, Multiply(sat, Invert(Rgb2020ToXyz))));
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
