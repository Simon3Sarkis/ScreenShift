using System.Runtime.InteropServices;
using System.Text;

namespace ScreenShift.Core.Color;

/// <summary>
/// NVIDIA: NvAPI_Disp_ColorControl, the call behind "Use NVIDIA color settings" in the NVIDIA Control Panel
/// (output color format, output dynamic range, output color depth). nvapi64.dll ships with every NVIDIA driver.
/// Functions are looked up by their published interface IDs through nvapi_QueryInterface.
/// </summary>
public sealed unsafe class NvColor : IColorBackend
{
    public string Vendor => "NVIDIA";
    public bool Available { get; }

    // Interface IDs from the public NVAPI headers.
    const uint IdInitialize = 0x0150E828, IdGetDisplayIdByName = 0xAE457190, IdColorControl = 0x92F9D80D;

    const byte CmdGet = 1, CmdSet = 2, CmdIsSupported = 3;
    const byte FmtRgb = 0, Fmt422 = 1, Fmt444 = 2, Fmt420 = 3, FmtAuto = 0xFF;
    const byte ColorimetryAuto = 0xFF, ColorimetryRgb = 0, ColorimetryYcc709 = 2;
    const byte RangeFull = 0 /*VESA*/, RangeLimited = 1 /*CEA*/, RangeAuto = 2;
    const int PolicyUser = 0, PolicyBestQuality = 1;

    /// <summary>NV_COLOR_DATA_V5 as the driver reads it (24 bytes): version, size, cmd, then the data block at offset 8.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct ColorData
    {
        public uint version;        // sizeof | (5 << 16)
        public ushort size;
        public byte cmd;
        byte pad0;
        public byte colorFormat, colorimetry, dynamicRange;
        byte pad1;
        public int bpc;             // NV_BPC: 0 default, 1=6, 2=8, 3=10, 4=12, 5=16
        public int colorSelectionPolicy;
        public int depth;           // NV_DESKTOP_COLOR_DEPTH, 0 = default
    }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern nint QueryInterface(uint id);

    readonly delegate* unmanaged[Cdecl]<byte*, uint*, int> _getDisplayId;
    readonly delegate* unmanaged[Cdecl]<uint, ColorData*, int> _colorControl;

    public NvColor()
    {
        try
        {
            var init = (delegate* unmanaged[Cdecl]<int>)QueryInterface(IdInitialize);
            _getDisplayId = (delegate* unmanaged[Cdecl]<byte*, uint*, int>)QueryInterface(IdGetDisplayIdByName);
            _colorControl = (delegate* unmanaged[Cdecl]<uint, ColorData*, int>)QueryInterface(IdColorControl);
            Available = init != null && _getDisplayId != null && _colorControl != null && init() == 0;
            if (!Available) Log.Write("NVAPI: not available");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Available = false;
        }
    }

    uint? DisplayId(string gdi)
    {
        var name = Encoding.ASCII.GetBytes(gdi + "\0");
        uint id;
        fixed (byte* p = name)
            return _getDisplayId(p, &id) == 0 ? id : null;
    }

    static ColorData New(byte cmd) => new() { version = (uint)sizeof(ColorData) | (5u << 16), size = (ushort)sizeof(ColorData), cmd = cmd };

    public ColorState? Read(string gdi)
    {
        if (!Available || DisplayId(gdi) is not uint id) return null;
        var d = New(CmdGet);
        int r = _colorControl(id, &d);
        if (r != 0) { Log.Write($"NVAPI color get failed on {gdi}: {r}"); return null; }
        return new ColorState(ToFormat(d.colorFormat), ToRange(d.dynamicRange), ToDepth(d.bpc), d.colorSelectionPolicy != PolicyUser);
    }

    public ColorCaps? Caps(string gdi)
    {
        if (!Available || DisplayId(gdi) is not uint id) return null;
        var formats = new List<ColorFormat>();
        var depths = new HashSet<ColorDepth>();
        foreach (var (f, nf) in new[] { (ColorFormat.Rgb, FmtRgb), (ColorFormat.YCbCr444, Fmt444), (ColorFormat.YCbCr422, Fmt422), (ColorFormat.YCbCr420, Fmt420) })
        {
            bool any = false;
            for (int bpc = 1; bpc <= 5; bpc++)
            {
                var d = New(CmdIsSupported);
                d.colorFormat = nf;
                d.colorimetry = nf == FmtRgb ? ColorimetryRgb : ColorimetryYcc709;
                d.dynamicRange = RangeAuto;
                d.bpc = bpc;
                d.colorSelectionPolicy = PolicyUser;
                if (_colorControl(id, &d) == 0) { any = true; depths.Add(ToDepth(bpc)); }
            }
            if (any) formats.Add(f);
        }
        if (formats.Count == 0)   // driver doesn't answer the support question: offer the usual choices
        {
            formats.AddRange([ColorFormat.Rgb, ColorFormat.YCbCr444, ColorFormat.YCbCr422, ColorFormat.YCbCr420]);
            depths.UnionWith([ColorDepth.Bpc8, ColorDepth.Bpc10, ColorDepth.Bpc12]);
        }
        return new ColorCaps(Vendor, formats, [ColorRange.Full, ColorRange.Limited], depths.OrderBy(x => x).ToList(), CanAuto: true);
    }

    public string? Write(string gdi, ColorSetting want)
    {
        if (!Available) return "NVAPI isn't available.";
        if (DisplayId(gdi) is not uint id) return "The NVIDIA driver doesn't know this screen.";

        var d = New(CmdSet);
        if (want.IsDefault)
        {
            // Back to "Use default color settings": the driver picks the best format by itself.
            d.colorFormat = FmtAuto; d.colorimetry = ColorimetryAuto; d.dynamicRange = RangeAuto; d.bpc = 0;
            d.colorSelectionPolicy = PolicyBestQuality;
        }
        else
        {
            var now = Read(gdi);
            var fmt = want.Format != ColorFormat.Auto ? want.Format : now?.Format ?? ColorFormat.Rgb;
            var range = want.Range != ColorRange.Auto ? want.Range : now?.Range ?? ColorRange.Full;
            var depth = want.Depth != ColorDepth.Auto ? want.Depth : now?.Depth ?? ColorDepth.Bpc8;
            d.colorFormat = FromFormat(fmt);
            d.colorimetry = ColorimetryAuto;
            d.dynamicRange = range == ColorRange.Limited ? RangeLimited : RangeFull;
            d.bpc = FromDepth(depth);
            d.colorSelectionPolicy = PolicyUser;
        }
        int r = _colorControl(id, &d);
        if (r != 0 && d.colorimetry == ColorimetryAuto && !want.IsDefault)
        {
            // Some drivers want an explicit colorimetry.
            d.colorimetry = d.colorFormat == FmtRgb ? ColorimetryRgb : ColorimetryYcc709;
            r = _colorControl(id, &d);
        }
        return r == 0 ? null : r switch
        {
            -104 => "the screen or cable doesn't support that combination",
            -5 => "the driver refused those settings",
            _ => $"the NVIDIA driver refused it (error {r})",
        };
    }

    static ColorFormat ToFormat(byte f) => f switch { FmtRgb => ColorFormat.Rgb, Fmt444 => ColorFormat.YCbCr444, Fmt422 => ColorFormat.YCbCr422, Fmt420 => ColorFormat.YCbCr420, _ => ColorFormat.Auto };
    static byte FromFormat(ColorFormat f) => f switch { ColorFormat.Rgb => FmtRgb, ColorFormat.YCbCr444 => Fmt444, ColorFormat.YCbCr422 => Fmt422, ColorFormat.YCbCr420 => Fmt420, _ => FmtAuto };
    static ColorRange ToRange(byte r) => r switch { RangeFull => ColorRange.Full, RangeLimited => ColorRange.Limited, _ => ColorRange.Auto };
    static ColorDepth ToDepth(int b) => b switch { 1 => ColorDepth.Bpc6, 2 => ColorDepth.Bpc8, 3 => ColorDepth.Bpc10, 4 => ColorDepth.Bpc12, 5 => ColorDepth.Bpc16, _ => ColorDepth.Auto };
    static int FromDepth(ColorDepth d) => d switch { ColorDepth.Bpc6 => 1, ColorDepth.Bpc8 => 2, ColorDepth.Bpc10 => 3, ColorDepth.Bpc12 => 4, ColorDepth.Bpc16 => 5, _ => 0 };
}
