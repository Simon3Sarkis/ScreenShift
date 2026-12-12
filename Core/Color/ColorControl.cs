using ScreenShift.Native;
using static ScreenShift.Native.DisplayConfigApi;

namespace ScreenShift.Core.Color;

/// <summary>What a screen's driver lets you pick.</summary>
public sealed record ColorCaps(string Vendor, List<ColorFormat> Formats, List<ColorRange> Ranges, List<ColorDepth> Depths, bool CanAuto);

/// <summary>What the driver is sending right now. <see cref="Auto"/>: the driver picks by itself (nothing forced).</summary>
public sealed record ColorState(ColorFormat Format, ColorRange Range, ColorDepth Depth, bool Auto);

public interface IColorBackend
{
    string Vendor { get; }
    ColorCaps? Caps(string gdi);
    ColorState? Read(string gdi);
    /// <summary>Returns null on success, else a reason.</summary>
    string? Write(string gdi, ColorSetting want);
}

/// <summary>
/// Bit depth, RGB/YCbCr and full/limited range per screen. Windows has no API for these, so each graphics
/// driver's own interface is used: NVAPI for NVIDIA, ADL for AMD. The backend is picked per screen by which card drives it.
/// </summary>
public static class ColorControl
{
    static readonly Lazy<NvColor> Nv = new(() => new NvColor());
    static readonly Lazy<AmdColor> Amd = new(() => new AmdColor());

    public static IColorBackend? For(string gdi) => Gdi.VendorOf(gdi) switch
    {
        0x10DE => Nv.Value.Available ? Nv.Value : null,
        0x1002 => Amd.Value.Available ? Amd.Value : null,
        _ => null,
    };

    /// <summary>Why a screen has no color controls (for the UI).</summary>
    public static string Unsupported(string gdi) => Gdi.VendorOf(gdi) switch
    {
        0x10DE => "The NVIDIA driver's control interface (nvapi64.dll) couldn't be loaded.",
        0x1002 => "The AMD driver's control interface (atiadlxx.dll) couldn't be loaded.",
        0x8086 => "Intel graphics: bit depth and range can't be changed from here yet. Use Intel Graphics Command Center.",
        0 => "This is a virtual or remote screen, so there is no color output to set.",
        _ => "This graphics card's driver doesn't offer color settings to other apps.",
    };

    /// <summary>What Windows itself reports about the signal (any GPU): encoding and bits per color.</summary>
    public static string? WindowsSignal(LUID adapter, uint targetId)
    {
        var (enc, bits) = GetSignal(adapter, targetId);
        if (bits == 0) return null;
        string e = enc switch { 0 => "RGB", 1 => "YCbCr 4:4:4", 2 => "YCbCr 4:2:2", 3 => "YCbCr 4:2:0", _ => "" };
        return $"{e} {bits}-bit".Trim();
    }

    /// <summary>Applies a profile's color settings to the screens that are on. Returns problems (empty = fine).</summary>
    public static List<string> ApplyAll(IEnumerable<ColorSetting> settings)
    {
        var problems = new List<string>();
        var list = settings.ToList();
        if (list.Count == 0) return problems;
        var ids = Monitors.Identify();
        foreach (var c in list)
        {
            var gdi = ids.FirstOrDefault(kv => kv.Value.DevicePath.Equals(c.DevicePath, StringComparison.OrdinalIgnoreCase)).Key;
            if (gdi == null) continue;   // screen not on in this layout
            var be = For(gdi);
            if (be == null) continue;
            var now = be.Read(gdi);
            if (now != null && Same(now, c)) continue;   // nothing to do: avoids a needless re-sync
            var err = be.Write(gdi, c);
            if (err != null) problems.Add($"{c.Name}: {err}");
            else Log.Write($"Color set on {c.Name}: {c.Format} {c.Range} {c.Depth}");
        }
        return problems;
    }

    /// <summary>The color state of every screen that is on, for saving into a profile.</summary>
    public static List<ColorSetting> CaptureAll()
    {
        var list = new List<ColorSetting>();
        foreach (var (gdi, id) in Monitors.Identify())
        {
            var be = For(gdi);
            var st = be?.Read(gdi);
            if (st == null) continue;
            list.Add(st.Auto
                ? new ColorSetting { DevicePath = id.DevicePath, Name = id.Name }
                : new ColorSetting { DevicePath = id.DevicePath, Name = id.Name, Format = st.Format, Range = st.Range, Depth = st.Depth });
        }
        return list;
    }

    /// <summary>Is the screen already sending what's wanted? ("Automatic" fields match anything.)</summary>
    public static bool Same(ColorState now, ColorSetting want) =>
        want.IsDefault ? now.Auto
        : (want.Format == ColorFormat.Auto || now.Format == want.Format)
          && (want.Range == ColorRange.Auto || now.Range == want.Range)
          && (want.Depth == ColorDepth.Auto || now.Depth == want.Depth);

    public static string Label(ColorFormat f) => f switch
    {
        ColorFormat.Auto => "Automatic", ColorFormat.Rgb => "RGB", ColorFormat.YCbCr444 => "YCbCr 4:4:4",
        ColorFormat.YCbCr422 => "YCbCr 4:2:2", ColorFormat.YCbCr420 => "YCbCr 4:2:0", _ => f.ToString()
    };
    public static string Label(ColorRange r) => r switch { ColorRange.Auto => "Automatic", ColorRange.Full => "Full (0-255)", ColorRange.Limited => "Limited (16-235)", _ => r.ToString() };
    public static string Label(ColorDepth d) => d switch
    {
        ColorDepth.Auto => "Automatic", ColorDepth.Bpc6 => "6-bit", ColorDepth.Bpc8 => "8-bit", ColorDepth.Bpc10 => "10-bit",
        ColorDepth.Bpc12 => "12-bit", ColorDepth.Bpc16 => "16-bit", _ => d.ToString()
    };
}
