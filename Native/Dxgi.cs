using System.Runtime.InteropServices;

namespace ScreenShift.Native;

/// <summary>The few DirectX calls ScreenShift needs: what a screen reports to games, and a window that can show real HDR brightness.</summary>
public static unsafe class Dxgi
{
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* iid, nint* factory);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, int* levels, uint levelCount, uint sdk, nint* device, int* level, nint* context);

    static readonly Guid IidFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    static readonly Guid IidOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");
    static readonly Guid IidSwapChain3 = new("94d99bdb-f1f8-4ab0-b236-7da0170edab1");
    static readonly Guid IidContext1 = new("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1");
    static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static nint Fn(nint com, int slot) => (*(nint**)com)[slot];
    static int Query(nint com, Guid iid, nint* result) => ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Fn(com, 0))(com, &iid, result);
    static void Release(ref nint com) { if (com != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Fn(com, 2))(com); com = 0; }

    /// <summary>Brightness limits (nits) games get for a screen. Only meaningful while HDR is on. Null when not found.</summary>
    public static (double Min, double Peak, double Full, bool Hdr)? OutputLimits(string gdi)
    {
        nint factory = 0, adapter = 0, output = 0, output6 = 0;
        try
        {
            byte* d = stackalloc byte[160];
            var iid = IidFactory2;
            if (CreateDXGIFactory1(&iid, &factory) != 0) return null;
            for (uint a = 0; ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Fn(factory, 7))(factory, a, &adapter) == 0; a++)
            {
                for (uint o = 0; ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Fn(adapter, 7))(adapter, o, &output) == 0; o++)
                {
                    if (Query(output, IidOutput6, &output6) == 0)
                    {
                        // DXGI_OUTPUT_DESC1: name[32], rect, attached, rotation, monitor, bits, colour space, 4 xy pairs, min, max, max full frame
                        if (((delegate* unmanaged[Stdcall]<nint, byte*, int>)Fn(output6, 27))(output6, d) == 0 && new string((char*)d).Equals(gdi, StringComparison.OrdinalIgnoreCase))
                            return (*(float*)(d + 136), *(float*)(d + 140), *(float*)(d + 144), *(int*)(d + 100) == 12 /*G2084_NONE_P2020*/);
                        Release(ref output6);
                    }
                    Release(ref output);
                }
                Release(ref adapter);
            }
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { Release(ref output6); Release(ref output); Release(ref adapter); Release(ref factory); }
    }

    /// <summary>Draws plain rectangles with exact brightness (in nits, up to 10,000) into a window.</summary>
    public sealed class HdrSurface : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SwapChainDesc1 { public uint Width, Height, Format; public int Stereo; public uint SampleCount, SampleQuality, Usage, Buffers, Scaling, SwapEffect, AlphaMode, Flags; }

        nint _device, _context, _context1, _swap, _swap3;
        readonly int _width, _height;

        public HdrSurface(nint hwnd, int width, int height)
        {
            _width = width; _height = height;
            nint factory = 0;
            try
            {
                int hr = 0;
                fixed (nint* d = &_device) fixed (nint* c = &_context) hr = D3D11CreateDevice(0, 1 /*hardware*/, 0, 0x20 /*BGRA*/, null, 0, 7, d, null, c);
                Check(hr, "D3D11CreateDevice");
                fixed (nint* c1 = &_context1) Check(Query(_context, IidContext1, c1), "ID3D11DeviceContext1");
                var iid = IidFactory2;
                Check(CreateDXGIFactory1(&iid, &factory), "DXGI factory");
                var desc = new SwapChainDesc1 { Width = (uint)width, Height = (uint)height, Format = 10 /*R16G16B16A16_FLOAT*/, SampleCount = 1, Usage = 0x20 /*render target*/, Buffers = 2, SwapEffect = 4 /*FLIP_DISCARD*/ };
                fixed (nint* s = &_swap)
                    Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, SwapChainDesc1*, nint, nint, nint*, int>)Fn(factory, 15))(factory, _device, hwnd, &desc, 0, 0, s), "swap chain");
                fixed (nint* s3 = &_swap3) Check(Query(_swap, IidSwapChain3, s3), "IDXGISwapChain3");
                Check(((delegate* unmanaged[Stdcall]<nint, int, int>)Fn(_swap3, 38))(_swap3, 1 /*RGB_FULL_G10_NONE_P709: linear, 1.0 = 80 nits*/), "HDR colour space");
            }
            catch { Dispose(); throw; }
            finally { Release(ref factory); }
        }

        static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8})"); }

        /// <summary>Rectangles are drawn in order, in pixels; colours are linear red, green, blue in nits.</summary>
        public void Draw(IReadOnlyList<(int X, int Y, int W, int H, double R, double G, double B)> rects)
        {
            nint buffer = 0, view = 0;
            try
            {
                var iid = IidTexture2D;
                Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Fn(_swap, 9))(_swap, 0, &iid, &buffer), "back buffer");
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Fn(_device, 9))(_device, buffer, 0, &view), "render target");
                float* c = stackalloc float[4] { 0, 0, 0, 1 };
                ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Fn(_context, 50))(_context, view, c);
                foreach (var q in rects)
                {
                    c[0] = (float)(q.R / 80); c[1] = (float)(q.G / 80); c[2] = (float)(q.B / 80);
                    var r = new RECT { Left = Math.Clamp(q.X, 0, _width), Top = Math.Clamp(q.Y, 0, _height), Right = Math.Clamp(q.X + q.W, 0, _width), Bottom = Math.Clamp(q.Y + q.H, 0, _height) };
                    if (r.Right > r.Left && r.Bottom > r.Top)
                        ((delegate* unmanaged[Stdcall]<nint, nint, float*, RECT*, uint, void>)Fn(_context1, 132))(_context1, view, c, &r, 1);   // ClearView
                }
                Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Fn(_swap, 8))(_swap, 1, 0), "present");
            }
            finally { Release(ref view); Release(ref buffer); }
        }

        public void Dispose()
        {
            if (_context != 0) ((delegate* unmanaged[Stdcall]<nint, void>)Fn(_context, 110))(_context);   // ClearState
            Release(ref _swap3); Release(ref _swap); Release(ref _context1); Release(ref _context); Release(ref _device);
            GC.SuppressFinalize(this);
        }
    }
}
