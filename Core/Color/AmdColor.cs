using System.Runtime.InteropServices;
using System.Text;

namespace ScreenShift.Core.Color;

/// <summary>
/// AMD: the Display Library (ADL, atiadlxx.dll, ships with every Radeon driver), the same settings as
/// AMD Software &gt; Display: "Color Depth" and "Pixel Format" (RGB full/limited, YCbCr 4:4:4 / 4:2:2 / 4:2:0).
/// </summary>
public sealed unsafe class AmdColor : IColorBackend
{
    public string Vendor => "AMD";
    public bool Available { get; }

    const int PixRgbFull = 1, PixYcbcr444 = 2, PixYcbcr422 = 4, PixRgbLimited = 8, PixYcbcr420 = 16;
    const int Depth666 = 1, Depth888 = 2, Depth101010 = 3, Depth121212 = 4, Depth161616 = 6;
    const int InfoConnected = 0x1, InfoMapped = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct AdapterInfo
    {
        public int iSize, iAdapterIndex;
        public fixed byte strUDID[256];
        public int iBusNumber, iDeviceNumber, iFunctionNumber, iVendorID;
        public fixed byte strAdapterName[256];
        public fixed byte strDisplayName[256];
        public int iPresent, iExist;
        public fixed byte strDriverPath[256];
        public fixed byte strDriverPathExt[256];
        public fixed byte strPNPString[256];
        public int iOSDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DisplayInfo
    {
        public int iDisplayLogicalIndex, iDisplayPhysicalIndex, iDisplayLogicalAdapterIndex, iDisplayPhysicalAdapterIndex;
        public int iDisplayControllerIndex;
        public fixed byte strDisplayName[256];
        public fixed byte strDisplayManufacturerName[256];
        public int iDisplayType, iDisplayOutputType, iDisplayConnector, iDisplayInfoMask, iDisplayInfoValue;
    }

    const string Dll = "atiadlxx.dll";
    [DllImport(Dll)] static extern int ADL2_Main_Control_Create(delegate* unmanaged[Stdcall]<int, nint> alloc, int enumConnected, nint* ctx);
    [DllImport(Dll)] static extern int ADL2_Adapter_NumberOfAdapters_Get(nint ctx, int* n);
    [DllImport(Dll)] static extern int ADL2_Adapter_AdapterInfo_Get(nint ctx, AdapterInfo* info, int size);
    [DllImport(Dll)] static extern int ADL2_Display_DisplayInfo_Get(nint ctx, int adapter, int* n, DisplayInfo** info, int forceDetect);
    [DllImport(Dll)] static extern int ADL2_Display_ColorDepth_Get(nint ctx, int adapter, int display, int* depth);
    [DllImport(Dll)] static extern int ADL2_Display_ColorDepth_Set(nint ctx, int adapter, int display, int depth);
    [DllImport(Dll)] static extern int ADL2_Display_PixelFormat_Get(nint ctx, int adapter, int display, int* fmt);
    [DllImport(Dll)] static extern int ADL2_Display_PixelFormat_Set(nint ctx, int adapter, int display, int fmt);
    [DllImport(Dll)] static extern int ADL2_Display_SupportedPixelFormat_Get(nint ctx, int adapter, int display, int* fmt);

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static nint Alloc(int size) => Marshal.AllocHGlobal(size);

    readonly nint _ctx;

    public AmdColor()
    {
        try
        {
            nint ctx;
            Available = ADL2_Main_Control_Create(&Alloc, 1, &ctx) == 0 && ctx != 0;
            _ctx = ctx;
            if (!Available) Log.Write("ADL: not available");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Available = false;
        }
    }

    /// <summary>ADL (adapter, display) indexes of the screen on a GDI source.</summary>
    (int Adapter, int Display)? Find(string gdi)
    {
        if (!Available) return null;
        int n;
        if (ADL2_Adapter_NumberOfAdapters_Get(_ctx, &n) != 0 || n <= 0) return null;
        var infos = new AdapterInfo[n];
        fixed (AdapterInfo* p = infos)
            if (ADL2_Adapter_AdapterInfo_Get(_ctx, p, sizeof(AdapterInfo) * n) != 0) return null;
        for (int i = 0; i < n; i++)
        {
            string name;
            fixed (byte* s = infos[i].strDisplayName) name = Str(s);
            if (!name.Equals(gdi, StringComparison.OrdinalIgnoreCase)) continue;
            int adapter = infos[i].iAdapterIndex, count;
            DisplayInfo* di = null;
            if (ADL2_Display_DisplayInfo_Get(_ctx, adapter, &count, &di, 0) != 0 || di == null) continue;
            try
            {
                for (int d = 0; d < count; d++)
                {
                    var x = di[d];
                    if ((x.iDisplayInfoValue & (InfoConnected | InfoMapped)) == (InfoConnected | InfoMapped) && x.iDisplayLogicalAdapterIndex == adapter)
                        return (adapter, x.iDisplayLogicalIndex);
                }
            }
            finally { Marshal.FreeHGlobal((nint)di); }
        }
        return null;
    }

    static string Str(byte* s)
    {
        int len = 0;
        while (len < 256 && s[len] != 0) len++;
        return Encoding.ASCII.GetString(s, len);
    }

    public ColorState? Read(string gdi)
    {
        if (Find(gdi) is not var (a, d)) return null;
        int fmt, depth;
        if (ADL2_Display_PixelFormat_Get(_ctx, a, d, &fmt) != 0) return null;
        if (ADL2_Display_ColorDepth_Get(_ctx, a, d, &depth) != 0) depth = 0;
        var (f, r) = FromPixel(fmt);
        return new ColorState(f, r, FromDepth(depth), Auto: false);
    }

    public ColorCaps? Caps(string gdi)
    {
        if (Find(gdi) is not var (a, d)) return null;
        int sup;
        var formats = new List<ColorFormat>();
        var ranges = new List<ColorRange>();
        if (ADL2_Display_SupportedPixelFormat_Get(_ctx, a, d, &sup) == 0 && sup != 0)
        {
            if ((sup & (PixRgbFull | PixRgbLimited)) != 0) formats.Add(ColorFormat.Rgb);
            if ((sup & PixYcbcr444) != 0) formats.Add(ColorFormat.YCbCr444);
            if ((sup & PixYcbcr422) != 0) formats.Add(ColorFormat.YCbCr422);
            if ((sup & PixYcbcr420) != 0) formats.Add(ColorFormat.YCbCr420);
            if ((sup & PixRgbFull) != 0) ranges.Add(ColorRange.Full);
            if ((sup & PixRgbLimited) != 0) ranges.Add(ColorRange.Limited);
        }
        else { formats.AddRange([ColorFormat.Rgb, ColorFormat.YCbCr444, ColorFormat.YCbCr422]); ranges.AddRange([ColorRange.Full, ColorRange.Limited]); }
        return new ColorCaps(Vendor, formats, ranges, [ColorDepth.Bpc6, ColorDepth.Bpc8, ColorDepth.Bpc10, ColorDepth.Bpc12], CanAuto: false);
    }

    public string? Write(string gdi, ColorSetting want)
    {
        if (Find(gdi) is not var (a, d)) return "The AMD driver doesn't know this screen.";
        var now = Read(gdi);
        if (want.Format != ColorFormat.Auto || want.Range != ColorRange.Auto)
        {
            var fmt = want.Format != ColorFormat.Auto ? want.Format : now?.Format ?? ColorFormat.Rgb;
            var range = want.Range != ColorRange.Auto ? want.Range : now?.Range ?? ColorRange.Full;
            int pix = fmt switch
            {
                ColorFormat.YCbCr444 => PixYcbcr444, ColorFormat.YCbCr422 => PixYcbcr422, ColorFormat.YCbCr420 => PixYcbcr420,
                _ => range == ColorRange.Limited ? PixRgbLimited : PixRgbFull,
            };
            int r = ADL2_Display_PixelFormat_Set(_ctx, a, d, pix);
            if (r != 0) return $"the AMD driver refused the pixel format (error {r})";
        }
        if (want.Depth != ColorDepth.Auto)
        {
            int depth = want.Depth switch { ColorDepth.Bpc6 => Depth666, ColorDepth.Bpc10 => Depth101010, ColorDepth.Bpc12 => Depth121212, ColorDepth.Bpc16 => Depth161616, _ => Depth888 };
            int r = ADL2_Display_ColorDepth_Set(_ctx, a, d, depth);
            if (r != 0) return $"the AMD driver refused the color depth (error {r})";
        }
        return null;
    }

    static (ColorFormat, ColorRange) FromPixel(int p) => p switch
    {
        PixRgbFull => (ColorFormat.Rgb, ColorRange.Full),
        PixRgbLimited => (ColorFormat.Rgb, ColorRange.Limited),
        PixYcbcr444 => (ColorFormat.YCbCr444, ColorRange.Limited),
        PixYcbcr422 => (ColorFormat.YCbCr422, ColorRange.Limited),
        PixYcbcr420 => (ColorFormat.YCbCr420, ColorRange.Limited),
        _ => (ColorFormat.Auto, ColorRange.Auto),
    };

    static ColorDepth FromDepth(int d) => d switch
    {
        Depth666 => ColorDepth.Bpc6, Depth888 => ColorDepth.Bpc8, Depth101010 => ColorDepth.Bpc10, Depth121212 => ColorDepth.Bpc12, Depth161616 => ColorDepth.Bpc16, _ => ColorDepth.Auto
    };
}
