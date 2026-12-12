using System.Runtime.InteropServices;

namespace ScreenShift.Native;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public unsafe struct DEVMODEW
{
    public fixed char dmDeviceName[32];
    public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
    public uint dmFields;
    public POINT dmPosition;               // display branch of the union
    public uint dmDisplayOrientation, dmDisplayFixedOutput;
    public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
    public fixed char dmFormName[32];
    public ushort dmLogPixels;
    public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public unsafe struct DISPLAY_DEVICEW
{
    public uint cb;
    public fixed char DeviceName[32];
    public fixed char DeviceString[128];
    public uint StateFlags;
    public fixed char DeviceID[128];
    public fixed char DeviceKey[128];
}

public readonly record struct DisplayMode(int Width, int Height, int Hz);

/// <summary>Classic GDI display settings: modes, position, orientation and primary (what Windows Settings itself uses).</summary>
public static unsafe class Gdi
{
    public const uint DM_POSITION = 0x20, DM_DISPLAYORIENTATION = 0x80, DM_BITSPERPEL = 0x40000, DM_PELSWIDTH = 0x80000,
        DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
    public const uint CDS_UPDATEREGISTRY = 0x1, CDS_SET_PRIMARY = 0x10, CDS_NORESET = 0x10000000;
    const int ENUM_CURRENT_SETTINGS = -1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsExW(string dev, int mode, ref DEVMODEW dm, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string? dev, DEVMODEW* dm, nint hwnd, uint flags, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string? dev, uint index, ref DISPLAY_DEVICEW dd, uint flags);

    public static DEVMODEW? Current(string gdi)
    {
        var dm = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
        return EnumDisplaySettingsExW(gdi, ENUM_CURRENT_SETTINGS, ref dm, 0) ? dm : null;
    }

    /// <summary>Every resolution/refresh combination the screen offers (unrotated, 32-bit), largest first.</summary>
    public static List<DisplayMode> Modes(string gdi)
    {
        var set = new HashSet<DisplayMode>();
        var dm = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
        for (int i = 0; EnumDisplaySettingsExW(gdi, i, ref dm, 0); i++)
        {
            if (dm.dmBitsPerPel != 32) continue;
            // Modes are listed in the current orientation; store them landscape (unrotated).
            bool portrait = dm.dmDisplayOrientation is 1 or 3;
            int w = (int)(portrait ? dm.dmPelsHeight : dm.dmPelsWidth), h = (int)(portrait ? dm.dmPelsWidth : dm.dmPelsHeight);
            set.Add(new DisplayMode(w, h, (int)dm.dmDisplayFrequency));
        }
        return set.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.Width).ThenByDescending(m => m.Hz).ToList();
    }

    /// <summary>Queues a change for one screen (applied by <see cref="Commit"/>). Width/height are unrotated.</summary>
    public static int Stage(string gdi, int x, int y, int width, int height, int hz, int orientation, bool primary)
    {
        var dm = new DEVMODEW { dmSize = (ushort)sizeof(DEVMODEW) };
        bool portrait = orientation is 1 or 3;
        dm.dmPelsWidth = (uint)(portrait ? height : width);
        dm.dmPelsHeight = (uint)(portrait ? width : height);
        dm.dmDisplayFrequency = (uint)hz;
        dm.dmDisplayOrientation = (uint)orientation;
        dm.dmPosition = new POINT(x, y);
        dm.dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYORIENTATION | (hz > 0 ? DM_DISPLAYFREQUENCY : 0);
        uint flags = CDS_UPDATEREGISTRY | CDS_NORESET | (primary ? CDS_SET_PRIMARY : 0);
        return ChangeDisplaySettingsExW(gdi, &dm, 0, flags, 0);
    }

    /// <summary>Applies everything queued with <see cref="Stage"/> in one go.</summary>
    public static int Commit() => ChangeDisplaySettingsExW(null, null, 0, 0, 0);

    public static string Describe(int code) => code switch
    {
        0 => "OK", 1 => "a restart is needed", -1 => "the driver refused the mode", -2 => "that mode isn't supported",
        -3 => "the settings couldn't be saved", -4 => "invalid flags", -5 => "invalid settings", -6 => "dual view problem", _ => $"error {code}"
    };

    /// <summary>PCI vendor of the graphics card that drives a GDI source (\\.\DISPLAYn): 0x10DE NVIDIA, 0x1002 AMD, 0x8086 Intel.</summary>
    public static int VendorOf(string gdi)
    {
        var dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++)
        {
            if (new string(dd.DeviceName).Equals(gdi, StringComparison.OrdinalIgnoreCase))
            {
                var id = new string(dd.DeviceID);   // e.g. PCI\VEN_10DE&DEV_2684&...
                int at = id.IndexOf("VEN_", StringComparison.OrdinalIgnoreCase);
                return at >= 0 && int.TryParse(id.AsSpan(at + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : 0;
            }
            dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        }
        return 0;
    }

    /// <summary>Name of the graphics card that drives a GDI source.</summary>
    public static string AdapterName(string gdi)
    {
        var dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++)
        {
            if (new string(dd.DeviceName).Equals(gdi, StringComparison.OrdinalIgnoreCase)) return new string(dd.DeviceString);
            dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
        }
        return "";
    }
}
