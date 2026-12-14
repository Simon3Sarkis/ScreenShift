using System.Runtime.InteropServices;
using System.Text;

namespace ScreenShift.Native;

/// <summary>Access to NVIDIA's public driver API (nvapi64.dll). Interface IDs and struct layouts are from the public NVAPI headers.</summary>
public static unsafe class NvApi
{
    const uint IdInitialize = 0x0150E828, IdGetDisplayIdByName = 0xAE457190, IdGetErrorMessage = 0x6C2D048C;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern nint QueryInterface(uint id);

    static readonly Lazy<bool> Ready = new(() =>
    {
        try
        {
            var init = (delegate* unmanaged[Cdecl]<int>)QueryInterface(IdInitialize);
            return init != null && init() == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    });

    /// <summary>True when an NVIDIA driver is installed and answers.</summary>
    public static bool Available => Ready.Value;

    /// <summary>Function pointer for an interface ID, or 0 when this driver doesn't have it.</summary>
    public static nint Get(uint id) => Available ? QueryInterface(id) : 0;

    public static uint Version(int size, int version) => (uint)size | ((uint)version << 16);

    /// <summary>NVAPI's ID for a screen given its GDI name (\\.\DISPLAY1). Null when it isn't on an NVIDIA card.</summary>
    public static uint? DisplayId(string gdi)
    {
        var fn = (delegate* unmanaged[Cdecl]<byte*, uint*, int>)Get(IdGetDisplayIdByName);
        if (fn == null) return null;
        uint id;
        fixed (byte* p = Encoding.ASCII.GetBytes(gdi + "\0")) return fn(p, &id) == 0 ? id : null;
    }

    public static string Error(int status)
    {
        var fn = (delegate* unmanaged[Cdecl]<int, byte*, int>)Get(IdGetErrorMessage);
        byte* buf = stackalloc byte[64];
        return fn != null && fn(status, buf) == 0 ? $"{Marshal.PtrToStringAnsi((nint)buf)} ({status})" : $"NVAPI error {status}";
    }
}
