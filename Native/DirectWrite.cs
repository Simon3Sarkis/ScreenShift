using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenShift.Native;

/// <summary>Live DirectWrite rendering parameters resolved by Windows for a display.</summary>
public sealed record DWriteParams(
    float Gamma,
    float EnhancedContrast,
    float GrayscaleEnhancedContrast,
    float ClearTypeLevel,
    int PixelGeometry,   // 0 = Flat (grayscale), 1 = RGB, 2 = BGR
    int RenderingMode)
{
    public string GeometryName => PixelGeometry switch { 0 => "Grayscale (Flat)", 1 => "RGB", 2 => "BGR", _ => $"Mode {PixelGeometry}" };
    public string Summary => $"{GeometryName} · ClearType {Math.Round(ClearTypeLevel * 100):0}% · Gamma {Gamma:0.00} · Contrast {Math.Round(GrayscaleEnhancedContrast * 100):0}%/{Math.Round(EnhancedContrast * 100):0}%";
}

/// <summary>
/// Minimal zero-dependency DirectWrite + Direct2D interop:
/// reads what Windows actually resolves per monitor via IDWriteFactory::CreateMonitorRenderingParams,
/// and renders pixel-exact live DirectWrite samples with custom gamma/contrast/subpixel settings.
/// </summary>
public static unsafe class DirectWrite
{
    [DllImport("dwrite.dll")] static extern int DWriteCreateFactory(int factoryType, Guid* iid, nint* factory);
    [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int factoryType, Guid* iid, nint options, nint* factory);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint hdc, BITMAPINFO* pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint h);

    static readonly Guid IidDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    static readonly Guid IidDWriteFactory1 = new("30572f99-dac6-41db-a16e-0486307e606a");
    static readonly Guid IidRenderingParams1 = new("94413cf4-a6fc-4248-8b50-6674348fcad3");
    static readonly Guid IidD2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");

    static nint Fn(nint com, int slot) => (*(nint**)com)[slot];
    static int Query(nint com, Guid iid, nint* result) => ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Fn(com, 0))(com, &iid, result);
    static void Release(ref nint com) { if (com != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Fn(com, 2))(com); com = 0; }

    [StructLayout(LayoutKind.Sequential)]
    struct D2D1_RENDER_TARGET_PROPERTIES
    {
        public uint type, format, alphaMode;
        public float dpiX, dpiY;
        public uint usage, minLevel;
    }

    [StructLayout(LayoutKind.Sequential)] struct D2D1_COLOR_F { public float r, g, b, a; }
    [StructLayout(LayoutKind.Sequential)] struct D2D1_RECT_F { public float left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    /// <summary>Reads the actual DirectWrite rendering parameters Windows resolves for <paramref name="hMonitor"/>.</summary>
    public static DWriteParams? ReadMonitorParams(nint hMonitor)
    {
        nint factory = 0, p = 0, p1 = 0;
        try
        {
            var iid = IidDWriteFactory;
            if (DWriteCreateFactory(0 /*SHARED*/, &iid, &factory) != 0 || factory == 0) return null;
            // IDWriteFactory::CreateMonitorRenderingParams = slot 11
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Fn(factory, 11))(factory, hMonitor, &p) != 0 || p == 0) return null;

            float gamma = ((delegate* unmanaged[Stdcall]<nint, float>)Fn(p, 3))(p);
            float enh = ((delegate* unmanaged[Stdcall]<nint, float>)Fn(p, 4))(p);
            float ct = ((delegate* unmanaged[Stdcall]<nint, float>)Fn(p, 5))(p);
            int geom = ((delegate* unmanaged[Stdcall]<nint, int>)Fn(p, 6))(p);
            int mode = ((delegate* unmanaged[Stdcall]<nint, int>)Fn(p, 7))(p);
            float grayEnh = enh;
            if (Query(p, IidRenderingParams1, &p1) == 0 && p1 != 0)
                grayEnh = ((delegate* unmanaged[Stdcall]<nint, float>)Fn(p1, 8))(p1);
            return new DWriteParams(gamma, enh, grayEnh, ct, geom, mode);
        }
        catch { return null; }
        finally { Release(ref p1); Release(ref p); Release(ref factory); }
    }

    /// <summary>One text block to draw in a live DirectWrite preview.</summary>
    public readonly record struct TextLine(string FontFamily, float SizeDip, int Weight, string Text, float YDip);

    /// <summary>
    /// Renders authentic DirectWrite text with custom gamma, contrast, ClearType level, and pixel geometry
    /// into a 1:1 physical-pixel BGRA buffer (and returns a WPF WriteableBitmap at the monitor's exact DPI).
    /// </summary>
    public static WriteableBitmap? RenderPreview(
        int dipWidth, int dipHeight, double dpiScale,
        bool darkMode,
        float gamma, float enhancedContrast, float grayscaleEnhancedContrast, float clearTypeLevel, int pixelGeometry,
        IReadOnlyList<TextLine> lines)
    {
        int pxW = Math.Max(32, (int)Math.Round(dipWidth * dpiScale));
        int pxH = Math.Max(32, (int)Math.Round(dipHeight * dpiScale));
        var pixels = RenderPixels(pxW, pxH, (float)(96.0 * dpiScale), darkMode, gamma, enhancedContrast, grayscaleEnhancedContrast, clearTypeLevel, pixelGeometry, lines);
        if (pixels == null) return null;
        var wb = new WriteableBitmap(pxW, pxH, 96.0 * dpiScale, 96.0 * dpiScale, PixelFormats.Pbgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, pxW, pxH), pixels, pxW * 4, 0);
        wb.Freeze();
        return wb;
    }

    /// <summary>Offscreen BGRA render into raw bytes (also testable headlessly from --selftest).</summary>
    public static byte[]? RenderPixels(
        int pxW, int pxH, float dpi,
        bool darkMode,
        float gamma, float enhancedContrast, float grayscaleEnhancedContrast, float clearTypeLevel, int pixelGeometry,
        IReadOnlyList<TextLine> lines)
    {
        nint dwFactory = 0, dwFactory1 = 0, d2dFactory = 0, rt = 0, customParams = 0, brush = 0;
        nint hdc = 0, bmp = 0, oldBmp = 0;
        try
        {
            var dwIid = IidDWriteFactory;
            if (DWriteCreateFactory(0, &dwIid, &dwFactory) != 0 || dwFactory == 0) return null;
            Query(dwFactory, IidDWriteFactory1, &dwFactory1);

            var d2dIid = IidD2D1Factory;
            if (D2D1CreateFactory(0 /*SINGLE_THREADED*/, &d2dIid, 0, &d2dFactory) != 0 || d2dFactory == 0) return null;

            // Create 32-bit top-down DIBSection
            hdc = CreateCompatibleDC(0);
            if (hdc == 0) return null;
            var bi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER),
                    biWidth = pxW, biHeight = -pxH, // top-down
                    biPlanes = 1, biBitCount = 32, biCompression = 0,
                }
            };
            bmp = CreateDIBSection(hdc, &bi, 0, out nint bits, 0, 0);
            if (bmp == 0 || bits == 0) return null;
            oldBmp = SelectObject(hdc, bmp);

            // Create ID2D1DCRenderTarget (DXGI_FORMAT_B8G8R8A8_UNORM = 87, D2D1_ALPHA_MODE_IGNORE = 3 for ClearType support)
            var props = new D2D1_RENDER_TARGET_PROPERTIES
            {
                type = 0 /*DEFAULT*/, format = 87 /*B8G8R8A8_UNORM*/, alphaMode = 3 /*IGNORE*/,
                dpiX = dpi, dpiY = dpi, usage = 0, minLevel = 0,
            };
            // ID2D1Factory::CreateDCRenderTarget = slot 16
            if (((delegate* unmanaged[Stdcall]<nint, D2D1_RENDER_TARGET_PROPERTIES*, nint*, int>)Fn(d2dFactory, 16))(d2dFactory, &props, &rt) != 0 || rt == 0) return null;

            var rc = new RECT { Left = 0, Top = 0, Right = pxW, Bottom = pxH };
            // ID2D1DCRenderTarget::BindDC = slot 57
            if (((delegate* unmanaged[Stdcall]<nint, nint, RECT*, int>)Fn(rt, 57))(rt, hdc, &rc) != 0) return null;

            // Create custom rendering params (prefer IDWriteFactory1 slot 25 for GrayscaleEnhancedContrast)
            float g = Math.Clamp(gamma, 1.0f, 2.2f);
            float ec = Math.Clamp(enhancedContrast, 0.0f, 3.0f);
            float gec = Math.Clamp(grayscaleEnhancedContrast, 0.0f, 3.0f);
            float ct = Math.Clamp(clearTypeLevel, 0.0f, 1.0f);
            int geom = Math.Clamp(pixelGeometry, 0, 2);
            int hr;
            if (dwFactory1 != 0)
                hr = ((delegate* unmanaged[Stdcall]<nint, float, float, float, float, int, int, nint*, int>)Fn(dwFactory1, 25))(dwFactory1, g, ec, gec, ct, geom, 0 /*DEFAULT*/, &customParams);
            else
                hr = ((delegate* unmanaged[Stdcall]<nint, float, float, float, int, int, nint*, int>)Fn(dwFactory, 12))(dwFactory, g, ec, ct, geom, 0, &customParams);
            if (hr != 0 || customParams == 0) return null;

            // SetTextAntialiasMode (slot 34): 2 = GRAYSCALE when Flat or ClearType==0, else 1 = CLEARTYPE
            uint aaMode = (geom == 0 || ct <= 0.001f) ? 2u : 1u;
            ((delegate* unmanaged[Stdcall]<nint, uint, void>)Fn(rt, 34))(rt, aaMode);
            // SetTextRenderingParams (slot 36)
            ((delegate* unmanaged[Stdcall]<nint, nint, void>)Fn(rt, 36))(rt, customParams);

            var bg = darkMode ? new D2D1_COLOR_F { r = 0.07f, g = 0.07f, b = 0.08f, a = 1 } : new D2D1_COLOR_F { r = 0.98f, g = 0.98f, b = 0.98f, a = 1 };
            var fg = darkMode ? new D2D1_COLOR_F { r = 0.95f, g = 0.95f, b = 0.95f, a = 1 } : new D2D1_COLOR_F { r = 0.08f, g = 0.08f, b = 0.09f, a = 1 };
            // CreateSolidColorBrush (slot 8)
            if (((delegate* unmanaged[Stdcall]<nint, D2D1_COLOR_F*, nint, nint*, int>)Fn(rt, 8))(rt, &fg, 0, &brush) != 0 || brush == 0) return null;

            // BeginDraw (slot 48) + Clear (slot 47)
            ((delegate* unmanaged[Stdcall]<nint, void>)Fn(rt, 48))(rt);
            ((delegate* unmanaged[Stdcall]<nint, D2D1_COLOR_F*, void>)Fn(rt, 47))(rt, &bg);

            float dipW = pxW * 96.0f / dpi, dipH = pxH * 96.0f / dpi;
            foreach (var line in lines)
            {
                nint fmt = 0;
                try
                {
                    fixed (char* fam = line.FontFamily)
                    fixed (char* loc = "en-us")
                    {
                        // IDWriteFactory::CreateTextFormat = slot 15
                        if (((delegate* unmanaged[Stdcall]<nint, char*, nint, int, int, int, float, char*, nint*, int>)Fn(dwFactory, 15))
                            (dwFactory, fam, 0, line.Weight, 0 /*NORMAL*/, 5 /*NORMAL*/, line.SizeDip, loc, &fmt) != 0 || fmt == 0) continue;
                    }
                    var rect = new D2D1_RECT_F { left = 12, top = line.YDip, right = dipW - 12, bottom = dipH - 6 };
                    fixed (char* text = line.Text)
                    {
                        // ID2D1RenderTarget::DrawText = slot 27
                        ((delegate* unmanaged[Stdcall]<nint, char*, uint, nint, D2D1_RECT_F*, nint, uint, uint, void>)Fn(rt, 27))
                            (rt, text, (uint)line.Text.Length, fmt, &rect, brush, 0, 0);
                    }
                }
                finally { Release(ref fmt); }
            }

            ulong t1 = 0, t2 = 0;
            // EndDraw (slot 49)
            if (((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Fn(rt, 49))(rt, &t1, &t2) != 0) return null;

            var output = new byte[pxW * pxH * 4];
            Marshal.Copy(bits, output, 0, output.Length);
            // Force alpha = 255 since ALPHA_MODE_IGNORE leaves alpha undefined
            for (int i = 3; i < output.Length; i += 4) output[i] = 255;
            return output;
        }
        catch { return null; }
        finally
        {
            Release(ref brush);
            Release(ref customParams);
            Release(ref rt);
            Release(ref d2dFactory);
            Release(ref dwFactory1);
            Release(ref dwFactory);
            if (hdc != 0)
            {
                if (oldBmp != 0) SelectObject(hdc, oldBmp);
                if (bmp != 0) DeleteObject(bmp);
                DeleteDC(hdc);
            }
        }
    }
}
