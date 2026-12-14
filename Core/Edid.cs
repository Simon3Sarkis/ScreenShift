using Microsoft.Win32;

namespace ScreenShift.Core;

/// <summary>Reads what a monitor says about itself (EDID, as Windows stored it).</summary>
public static class Edid
{
    /// <summary>Finds the EDID from a device path like \\?\DISPLAY#GSM5B7F#5&amp;abc&amp;0&amp;UID4353#{guid}.</summary>
    public static byte[]? Read(string devicePath)
    {
        var p = devicePath.Split('#');
        if (p.Length < 3) return null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{p[1]}\{p[2]}\Device Parameters");
            return k?.GetValue("EDID") as byte[];
        }
        catch { return null; }
    }

    /// <summary>Highest refresh rate the monitor lists in its general range. 0 = unknown.</summary>
    public static int MaxRefresh(byte[]? e)
    {
        if (e is not { Length: >= 128 }) return 0;
        for (int d = 54; d <= 108; d += 18)
            if (e[d] == 0 && e[d + 1] == 0 && e[d + 3] == 0xFD) return e[d + 6] + ((e[d + 4] & 2) != 0 ? 255 : 0);
        return 0;
    }

    public static string Describe(byte[]? e) => e is { Length: >= 128 } ? $"EDID {e.Length} bytes, up to {MaxRefresh(e)} Hz" : "no EDID";

    /// <summary>Lowest refresh rate with variable refresh: the HDMI VRR field if there is one, else the monitor's general range. 0 = unknown.</summary>
    public static int MinRefresh(byte[]? e)
    {
        if (e is not { Length: >= 128 }) return 0;
        for (int b = 128; b + 128 <= e.Length; b += 128)
        {
            if (e[b] != 0x02) continue;   // CTA-861 block
            int end = b + Math.Clamp((int)e[b + 2], 4, 127);
            for (int i = b + 4; i < end;)
            {
                int len = e[i] & 0x1F;
                if (i + len >= b + 128) break;
                // HDMI Forum block (OUI C4-5D-D8): byte 8 of the payload holds the VRR minimum
                if (e[i] >> 5 == 3 && len >= 9 && e[i + 1] == 0xD8 && e[i + 2] == 0x5D && e[i + 3] == 0xC4 && (e[i + 9] & 0x3F) > 0) return e[i + 9] & 0x3F;
                i += len + 1;
            }
        }
        for (int d = 54; d <= 108; d += 18)
            if (e[d] == 0 && e[d + 1] == 0 && e[d + 3] == 0xFD) return e[d + 5] + ((e[d + 4] & 1) != 0 ? 255 : 0);
        return 0;
    }

    /// <summary>Colour primaries and white point as xy pairs (red, green, blue, white). Null when they make no sense.</summary>
    public static double[]? Primaries(byte[]? e)
    {
        if (e is not { Length: >= 128 }) return null;
        double C(int hi, int lo, int shift) => ((e[hi] << 2) | ((e[lo] >> shift) & 3)) / 1024.0;
        double[] p = [C(27, 25, 6), C(28, 25, 4), C(29, 25, 2), C(30, 25, 0), C(31, 26, 6), C(32, 26, 4), C(33, 26, 2), C(34, 26, 0)];
        return p[0] > 0.5 && p[3] > 0.5 && p[7] > 0.2 ? p : null;
    }
}
