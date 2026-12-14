using System.Buffers.Binary;
using System.Text;

namespace ScreenShift.Core.HdrTuning;

/// <summary>The parts of an HDR/SDR MHC2 calibration profile that matter here.</summary>
public sealed class HdrProfileData
{
    public double MinNits, PeakNits, FullFrameNits;
    public double[] Matrix = [1, 0, 0, 0, 1, 0, 0, 0, 1];
    /// <summary>4th column (translation offset) of the MHC2 3x4 matrix, preserved from any base profile.</summary>
    public double[] MatrixOffset = [0, 0, 0];
    /// <summary>Red, green, blue tables (0..1). Null = no change.</summary>
    public double[][]? Luts;
    /// <summary>Colorant, white point and adaptation tags, copied as they are.</summary>
    public Dictionary<string, byte[]> ColorTags = [];

    /// <summary>Looks a value up in a table, in between entries too.</summary>
    public double Map(int channel, double v)
    {
        if (Luts == null) return v;
        var l = Luts[channel];
        double p = Math.Clamp(v, 0, 1) * (l.Length - 1);
        int i = Math.Min((int)p, l.Length - 2);
        return l[i] + (l[i + 1] - l[i]) * (p - i);
    }
}

/// <summary>
/// Reads and writes ICC display profiles with Microsoft's "MHC2" tag: brightness limits for games, a colour matrix and
/// a lookup table that the graphics card applies to the HDR signal (learn.microsoft.com: "Windows hardware display color calibration pipeline").
/// It's the same kind of file the Windows HDR Calibration app makes.
/// </summary>
public static class HdrIcc
{
    static readonly string[] ColorTagNames = ["rXYZ", "gXYZ", "bXYZ", "wtpt", "chad"];

    static double S15(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadInt32BigEndian(d[o..]) / 65536.0;
    static int U32(ReadOnlySpan<byte> d, int o) => (int)BinaryPrimitives.ReadUInt32BigEndian(d[o..]);

    /// <summary>Null when the file has no HDR calibration in it.</summary>
    public static HdrProfileData? Read(byte[] file)
    {
        try
        {
            var d = file.AsSpan();
            var tags = new Dictionary<string, (int Offset, int Size)>();
            int n = U32(d, 128);
            for (int i = 0; i < n && i < 200; i++) tags[Encoding.ASCII.GetString(d.Slice(132 + 12 * i, 4))] = (U32(d, 136 + 12 * i), U32(d, 140 + 12 * i));
            if (!tags.TryGetValue("MHC2", out var mt)) return null;
            var m = d.Slice(mt.Offset, mt.Size);
            var p = new HdrProfileData { MinNits = S15(m, 12), PeakNits = S15(m, 16) };
            if (tags.TryGetValue("lumi", out var lt)) p.FullFrameNits = S15(d, lt.Offset + 12);
            int mo = U32(m, 20), count = U32(m, 8);
            if (mo > 0)
            {
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++) p.Matrix[r * 3 + c] = S15(m, mo + 16 * r + 4 * c);
                    p.MatrixOffset[r] = S15(m, mo + 16 * r + 12);
                }
            }
            if (count is >= 2 and <= 4096)
            {
                var luts = new double[3][];
                for (int c = 0; c < 3; c++)
                {
                    int o = U32(m, 24 + 4 * c) + 8;
                    luts[c] = new double[count];
                    for (int i = 0; i < count; i++) luts[c][i] = S15(m, o + 4 * i);
                }
                if (luts.Any(l => l.Where((v, i) => Math.Abs(v - i / (double)(count - 1)) > 1e-4).Any())) p.Luts = luts;   // a straight line changes nothing
            }
            foreach (var t in ColorTagNames)
                if (tags.TryGetValue(t, out var ct)) p.ColorTags[t] = d.Slice(ct.Offset, ct.Size).ToArray();
            return p;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException) { return null; }
    }

    static readonly double[] SrgbPrimaries = [0.640, 0.330, 0.300, 0.600, 0.150, 0.060, 0.3127, 0.3290];

    /// <summary>Linear RGB-to-CIE-XYZ matrix for primaries (rx,ry,gx,gy,bx,by,wx,wy), normalized so [1,1,1] maps to the white point.</summary>
    public static double[] PrimariesToXyz(double[] xy)
    {
        static double[] Xyz(double x, double y) => [x / y, 1, (1 - x - y) / y];
        var r = Xyz(xy[0], xy[1]); var g = Xyz(xy[2], xy[3]); var b = Xyz(xy[4], xy[5]); var w = Xyz(xy[6], xy[7]);
        double[] prim = [r[0], g[0], b[0], r[1], g[1], b[1], r[2], g[2], b[2]];
        var s = Apply(HdrCurve.Invert(prim), w);
        return
        [
            r[0] * s[0], g[0] * s[1], b[0] * s[2],
            r[1] * s[0], g[1] * s[1], b[1] * s[2],
            r[2] * s[0], g[2] * s[1], b[2] * s[2],
        ];
    }

    /// <summary>Ratio of the screen's CIE xy gamut triangle area to sRGB (e.g. 1.0 = sRGB, ~1.35 = DCI-P3, ~1.6 = QD-OLED).</summary>
    public static double GamutAreaRatio(double[] xy)
    {
        static double Area(double[] p) => Math.Abs((p[0] * (p[3] - p[5]) + p[2] * (p[5] - p[1]) + p[4] * (p[1] - p[3])) * 0.5);
        double s = Area(SrgbPrimaries);
        return s > 0 ? Area(xy) / s : 1.0;
    }

    /// <summary>
    /// SDR MHC2 XYZ-to-XYZ matrix that clamps a wide-gamut panel's native primaries down to sRGB,
    /// keeping D65 white neutral (uses the panel's primaries with D65 white).
    /// </summary>
    public static double[] SrgbClampMatrix(double[] xy)
    {
        // Use panel RGB primaries with D65 white so white balance isn't shifted by inaccurate EDID white points.
        double[] panelD65 = [xy[0], xy[1], xy[2], xy[3], xy[4], xy[5], 0.3127, 0.3290];
        var mSrgb = PrimariesToXyz(SrgbPrimaries);
        var mDisp = PrimariesToXyz(panelD65);
        return HdrCurve.Multiply(mSrgb, HdrCurve.Invert(mDisp));
    }

    /// <summary>Colour tags for a screen's primaries (red, green, blue, white as xy), adapted to D50 as ICC wants.</summary>
    public static Dictionary<string, byte[]> TagsFromPrimaries(double[] xy)
    {
        static double[] Xyz(double x, double y) => [x / y, 1, (1 - x - y) / y];
        var r = Xyz(xy[0], xy[1]); var g = Xyz(xy[2], xy[3]); var b = Xyz(xy[4], xy[5]); var w = Xyz(xy[6], xy[7]);
        double[] prim = [r[0], g[0], b[0], r[1], g[1], b[1], r[2], g[2], b[2]];
        var s = Apply(HdrCurve.Invert(prim), w);

        double[] brad = [0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296], d50 = [0.9642, 1, 0.8249];
        var cw = Apply(brad, w); var cd = Apply(brad, d50);
        double[] scale = [cd[0] / cw[0], 0, 0, 0, cd[1] / cw[1], 0, 0, 0, cd[2] / cw[2]];
        var chad = HdrCurve.Multiply(HdrCurve.Invert(brad), HdrCurve.Multiply(scale, brad));

        byte[] Col(double[] c, double k) => XyzTag(Apply(chad, [c[0] * k, c[1] * k, c[2] * k]));
        var sf = new byte[8 + 36];
        "sf32"u8.CopyTo(sf);
        for (int i = 0; i < 9; i++) PutS15(sf, 8 + 4 * i, chad[i]);
        return new() { ["rXYZ"] = Col(r, s[0]), ["gXYZ"] = Col(g, s[1]), ["bXYZ"] = Col(b, s[2]), ["wtpt"] = XyzTag(d50), ["chad"] = sf };
    }

    static double[] Apply(double[] m, double[] v) =>
        [m[0] * v[0] + m[1] * v[1] + m[2] * v[2], m[3] * v[0] + m[4] * v[1] + m[5] * v[2], m[6] * v[0] + m[7] * v[1] + m[8] * v[2]];

    static void PutS15(Span<byte> d, int o, double v) => BinaryPrimitives.WriteInt32BigEndian(d[o..], (int)Math.Round(Math.Clamp(v, -32767, 32767) * 65536));
    static void Put(Span<byte> d, int o, int v) => BinaryPrimitives.WriteInt32BigEndian(d[o..], v);

    static byte[] XyzTag(double[] v)
    {
        var d = new byte[20];
        "XYZ "u8.CopyTo(d);
        for (int i = 0; i < 3; i++) PutS15(d, 8 + 4 * i, v[i]);
        return d;
    }

    static byte[] TextTag(string s)
    {
        var t = Encoding.BigEndianUnicode.GetBytes(s);
        var d = new byte[28 + t.Length];
        "mluc"u8.CopyTo(d);
        Put(d, 8, 1); Put(d, 12, 12);
        "enUS"u8.CopyTo(d.AsSpan(16));
        Put(d, 20, t.Length); Put(d, 24, 28);
        t.CopyTo(d, 28);
        return d;
    }

    public static byte[] Write(HdrProfileData p, string description)
    {
        // MHC2: header, 3x4 matrix, then one table per channel
        int count = p.Luts?[0].Length ?? 2, lutSize = 8 + 4 * count;
        var mhc = new byte[36 + 48 + 3 * lutSize];
        "MHC2"u8.CopyTo(mhc);
        Put(mhc, 8, count);
        PutS15(mhc, 12, p.MinNits); PutS15(mhc, 16, p.PeakNits);
        Put(mhc, 20, 36);
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) PutS15(mhc, 36 + 16 * r + 4 * c, p.Matrix[r * 3 + c]);
            PutS15(mhc, 36 + 16 * r + 12, p.MatrixOffset[r]);
        }
        for (int c = 0; c < 3; c++)
        {
            int o = 84 + c * lutSize;
            Put(mhc, 24 + 4 * c, o);
            "sf32"u8.CopyTo(mhc.AsSpan(o));
            for (int i = 0; i < count; i++) PutS15(mhc, o + 8 + 4 * i, Math.Clamp(p.Luts?[c][i] ?? i, 0, 1));
        }

        var curve = new byte[16];                    // plain gamma 2.2, only used by apps that do their own colour management
        "curv"u8.CopyTo(curve);
        Put(curve, 8, 1);
        BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12), (ushort)(2.2 * 256));

        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", TextTag(description)), ("cprt", TextTag("Made by ScreenShift")),
            ("rTRC", curve), ("gTRC", curve), ("bTRC", curve), ("lumi", XyzTag([0, p.FullFrameNits, 0])),
        };
        tags.AddRange(ColorTagNames.Where(p.ColorTags.ContainsKey).Select(t => (t, p.ColorTags[t])));
        tags.Add(("MHC2", mhc));

        int pos = 132 + 12 * tags.Count;
        var placed = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);   // the three curves share one block
        foreach (var (_, data) in tags) if (placed.TryAdd(data, pos)) pos += (data.Length + 3) & ~3;

        var f = new byte[pos];
        Put(f, 0, pos);
        Put(f, 8, 0x04400000);
        "mntrRGB XYZ "u8.CopyTo(f.AsSpan(12));
        var now = DateTime.UtcNow;
        ushort[] date = [(ushort)now.Year, (ushort)now.Month, (ushort)now.Day, (ushort)now.Hour, (ushort)now.Minute, (ushort)now.Second];
        for (int i = 0; i < 6; i++) BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(24 + 2 * i), date[i]);
        "acspMSFT"u8.CopyTo(f.AsSpan(36));
        PutS15(f, 68, 0.9642); PutS15(f, 72, 1); PutS15(f, 76, 0.8249);
        Put(f, 128, tags.Count);
        for (int i = 0; i < tags.Count; i++)
        {
            var (sig, data) = tags[i];
            Encoding.ASCII.GetBytes(sig).CopyTo(f, 132 + 12 * i);
            Put(f, 136 + 12 * i, placed[data]);
            Put(f, 140 + 12 * i, data.Length);
            data.CopyTo(f, placed[data]);
        }
        return f;
    }
}
