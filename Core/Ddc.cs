using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ScreenShift.Native;

namespace ScreenShift.Core;

/// <summary>A monitor's own settings reached over the video cable (DDC/CI): brightness, contrast, input.</summary>
public sealed class DdcMonitor
{
    public string Gdi = "", Name = "", DevicePath = "";
    internal nint Handle;
    public int Brightness = -1, BrightnessMax = 100, Contrast = -1, ContrastMax = 100, Input = -1;
    public List<int> Inputs = [];
    public bool Supported => Brightness >= 0 || Contrast >= 0 || Inputs.Count > 0;
}

/// <summary>
/// DDC/CI through Windows' Monitor Configuration API (dxva2). Every call talks to the monitor over the cable and takes
/// 40-200 ms, so call this off the UI thread. Handles are kept until <see cref="Close"/>.
/// </summary>
public static unsafe partial class Ddc
{
    const byte VcpBrightness = 0x10, VcpContrast = 0x12, VcpInput = 0x60;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR { public nint hPhysicalMonitor; public fixed char szPhysicalMonitorDescription[128]; }

    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hmon, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetPhysicalMonitorsFromHMONITOR(nint hmon, uint count, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool DestroyPhysicalMonitor(nint h);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetVCPFeatureAndVCPFeatureReply(nint h, byte code, out uint type, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetVCPFeature(nint h, byte code, uint value);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetCapabilitiesStringLength(nint h, out uint len);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool CapabilitiesRequestAndCapabilitiesReply(nint h, byte[] buf, uint len);

    static readonly object Gate = new();
    static List<DdcMonitor> _open = [];

    /// <summary>Result of the last scan (for the tray flyout, which must open instantly).</summary>
    public static IReadOnlyList<DdcMonitor> Cached { get { lock (Gate) return [.. _open]; } }
    static readonly Dictionary<string, List<int>> CapsCache = new(StringComparer.OrdinalIgnoreCase);   // device path -> inputs

    /// <summary>Opens every active screen and reads what it supports. Slow: run on a worker thread.</summary>
    public static List<DdcMonitor> Scan()
    {
        lock (Gate)
        {
            CloseLocked();
            var ids = Monitors.Identify();
            foreach (var m in Monitors.Enumerate())
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(m.Handle, out uint n) || n == 0) continue;
                var arr = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(m.Handle, n, arr)) continue;
                for (int i = 0; i < n; i++)
                {
                    var id = ids.TryGetValue(m.GdiName, out var x) ? x : (m.GdiName, m.GdiName.Replace(@"\\.\", ""));
                    var d = new DdcMonitor { Gdi = m.GdiName, Name = id.Item2, DevicePath = id.Item1, Handle = arr[i].hPhysicalMonitor };
                    if (Read(d.Handle, VcpBrightness, out var cur, out var max)) { d.Brightness = (int)cur; d.BrightnessMax = (int)Math.Max(1, max); }
                    if (d.Brightness >= 0)   // a monitor that answers brightness usually speaks DDC/CI; only then ask for more
                    {
                        if (Read(d.Handle, VcpContrast, out cur, out max)) { d.Contrast = (int)cur; d.ContrastMax = (int)Math.Max(1, max); }
                        if (Read(d.Handle, VcpInput, out cur, out _)) d.Input = (int)(cur & 0xFF);
                        d.Inputs = InputsOf(d);
                    }
                    _open.Add(d);
                }
            }
            return [.. _open];
        }
    }

    static bool Read(nint h, byte code, out uint cur, out uint max)
    {
        // DDC/CI is a slow, lossy bus: one retry fixes most "no answer" cases.
        for (int i = 0; i < 2; i++)
            if (GetVCPFeatureAndVCPFeatureReply(h, code, out _, out cur, out max)) return true;
        cur = max = 0;
        return false;
    }

    static List<int> InputsOf(DdcMonitor d)
    {
        if (CapsCache.TryGetValue(d.DevicePath, out var cached)) return cached;
        var list = new List<int>();
        try
        {
            if (GetCapabilitiesStringLength(d.Handle, out uint len) && len > 0 && len < 8192)
            {
                var buf = new byte[len];
                if (CapabilitiesRequestAndCapabilitiesReply(d.Handle, buf, len))
                {
                    var caps = Encoding.ASCII.GetString(buf).TrimEnd('\0');
                    var m = InputList().Match(caps);
                    if (m.Success)
                        foreach (var tok in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            if (int.TryParse(tok, System.Globalization.NumberStyles.HexNumber, null, out int v)) list.Add(v);
                }
            }
        }
        catch (Exception ex) { Log.Write($"DDC caps failed on {d.Name}: {ex.Message}"); }
        if (d.Input >= 0 && !list.Contains(d.Input)) list.Insert(0, d.Input);
        CapsCache[d.DevicePath] = list;
        return list;
    }

    [GeneratedRegex(@"\b60\s*\(\s*([0-9A-Fa-f ]+)\)")]
    private static partial Regex InputList();

    public static bool SetBrightness(DdcMonitor d, int value) => Set(d, VcpBrightness, value);
    public static bool SetContrast(DdcMonitor d, int value) => Set(d, VcpContrast, value);
    public static bool SetInput(DdcMonitor d, int value) => Set(d, VcpInput, value);

    static bool Set(DdcMonitor d, byte code, int value)
    {
        lock (Gate)
        {
            if (d.Handle == 0) return false;
            for (int i = 0; i < 2; i++) if (SetVCPFeature(d.Handle, code, (uint)Math.Max(0, value))) return true;
            Log.Write($"DDC set {code:X2}={value} failed on {d.Name}");
            return false;
        }
    }

    public static void Close() { lock (Gate) CloseLocked(); }

    static void CloseLocked()
    {
        foreach (var d in _open) { if (d.Handle != 0) DestroyPhysicalMonitor(d.Handle); d.Handle = 0; }
        _open = [];
    }

    /// <summary>Common MCCS input codes. Some monitors (LG, Samsung) use their own numbers; those show as "Input 0x..".</summary>
    public static string InputName(int v) => v switch
    {
        0x01 => "VGA 1", 0x02 => "VGA 2", 0x03 => "DVI 1", 0x04 => "DVI 2", 0x05 => "Composite 1", 0x06 => "Composite 2",
        0x07 => "S-Video 1", 0x08 => "S-Video 2", 0x09 => "Tuner 1", 0x0C => "Component 1", 0x0D => "Component 2",
        0x0F => "DisplayPort 1", 0x10 => "DisplayPort 2", 0x11 => "HDMI 1", 0x12 => "HDMI 2", 0x13 => "HDMI 3", 0x14 => "HDMI 4",
        0x1B => "USB-C", 0x1C => "USB-C 2", 0x0E => "Component 3",
        _ => $"Input 0x{v:X2}",
    };
}
