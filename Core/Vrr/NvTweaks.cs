using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ScreenShift.Core.Vrr;

public enum TweakLevel { Normal, Care, Experimental }

/// <summary>One hidden driver value and the settings ScreenShift offers for it. Nothing outside <see cref="Choices"/> is ever written.</summary>
public sealed record NvTweak(string Name, string Group, string Title, string Desc, uint Default, TweakLevel Level, (string Label, uint Value)[] Choices);

/// <summary>
/// NVIDIA's undocumented variable-refresh values in the display driver's registry key. What each one does comes from the
/// driver analysis published with Orbmu2k's NvidiaGsyncTweaks (and u/PykeFeed's Reddit thread for frame doubling); the code here is
/// ScreenShift's own. The driver reads them once when it starts, so a change needs a driver (or PC) restart, and writing needs admin
/// rights: the app starts a second copy of itself elevated, for that one step only.
/// </summary>
public static class NvTweaks
{
    public const string FrameSplit = "vrrFrameSplitBehavior";
    public const uint SplitDefault = 0x80000055, SplitLowest = 0x80010055;

    const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\";
    const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    const string GDoubling = "Frame doubling (LFC)", GFlicker = "Flicker smoothing", GWhen = "When variable refresh is used",
                 GPointer = "Mouse pointer while a game stalls", GExperimental = "Experimental";

    static NvTweak T(string name, string group, string title, string desc, uint def, TweakLevel level, params (string, uint)[] choices) =>
        new(name, group, title, desc, def, level, choices);

    public static readonly NvTweak[] All =
    [
        T(FrameSplit, GDoubling, "When frame doubling starts",
            "The driver starts showing every frame twice before the monitor needs it: the faster the screen, the earlier (around 58 FPS at 240 Hz). A game near that point keeps jumping between one and two refreshes per frame, which flickers on OLED and can stutter. \"As late as possible\" waits for the monitor's real minimum.",
            SplitDefault, TweakLevel.Normal, ("NVIDIA default", SplitDefault), ("As late as possible", SplitLowest)),
        T("vrrDecayCoefficient", GDoubling, "How fast it follows the frame rate",
            "Weight of the newest frame in the driver's estimate. Lower means fewer switches near the threshold.",
            30, TweakLevel.Normal, ("Steady (10%)", 10), ("Calm (20%)", 20), ("Default (30%)", 30), ("Quick (50%)", 50), ("Instant (100%)", 100)),
        T("anomalousFrametimeDetectionCooldown", GDoubling, "Ignore single hitches",
            "A frame more than five times longer than usual is ignored once, then the filter pauses for this many frames.",
            10, TweakLevel.Care, ("5 frames", 5), ("Default (10 frames)", 10), ("30 frames", 30), ("60 frames", 60)),

        T("enableVrrFrameSmoothing", GFlicker, "Frame smoothing",
            "Holds a frame back for a moment so long and short frames become equal. Less brightness flicker for a little latency.",
            3, TweakLevel.Normal, ("On (default)", 3), ("Off (lowest latency)", 0)),
        T("vrrDeflickerMaxUs", GFlicker, "Longest delay per frame",
            "Upper limit for that delay. Higher evens out bigger differences but adds latency.",
            3000, TweakLevel.Normal, ("1 ms", 1000), ("2 ms", 2000), ("Default (3 ms)", 3000), ("5 ms", 5000), ("8 ms", 8000), ("12 ms", 12000)),
        T("vrrMonAdj", GFlicker, "Smoothing strength",
            "How much of the difference between long and short frames is corrected each frame.",
            50, TweakLevel.Normal, ("25%", 25), ("Default (50%)", 50), ("75%", 75), ("100%", 100)),
        T("vrrDeflickerMaxPulsar", GFlicker, "Limit on G-SYNC Pulsar monitors",
            "Only for Pulsar monitors: the delay is also kept below this share of the shortest frame.",
            60, TweakLevel.Normal, ("30%", 30), ("Default (60%)", 60), ("90%", 90)),

        T("VRRAlwaysOn", GWhen, "Keep it on all the time",
            "Also on the desktop and in windowed apps, even when nothing asks for it. A common cause of OLED flicker on the desktop.",
            0, TweakLevel.Care, ("Off (default)", 0), ("On", 1)),
        T("forceVrrTearingMode", GWhen, "Tearing",
            "Whether a frame may be shown the moment it's ready, even in the middle of a refresh.",
            0, TweakLevel.Care, ("Game decides (default)", 0), ("Always allow", 1), ("Never", 2)),
        T("disableOSVRR", GWhen, "Hide it from Windows",
            "Windows no longer sees variable refresh on this card, so it can't use it for windowed games. G-SYNC itself keeps working.",
            0, TweakLevel.Care, ("No (default)", 0), ("Yes", 1)),
        T("enableAdaptiveSync", GWhen, "Where it's offered",
            "Turning one off stops the driver from offering variable refresh there.",
            0x17, TweakLevel.Care, ("Everywhere (default)", 0x17), ("Not on HDMI", 0x07), ("Only with one screen on", 0x13)),
        T("vrrMaxRRx1k", GWhen, "Highest refresh rate",
            "The driver never lets a screen run faster than this while variable refresh is on. Applies to every screen on the card.",
            0, TweakLevel.Care, ("No limit (default)", 0), ("117 Hz", 117000), ("120 Hz", 120000), ("138 Hz", 138000), ("144 Hz", 144000), ("160 Hz", 160000), ("165 Hz", 165000), ("200 Hz", 200000), ("240 Hz", 240000)),

        T("enableVrrCursorRelease", GPointer, "Keep the pointer moving",
            "Without it the pointer can freeze in loading screens and menus.",
            1, TweakLevel.Care, ("On (default)", 1), ("Off", 0)),
        T("minVrrCursorFPS", GPointer, "Extra refreshes for the pointer",
            "Each extra refresh can show as a small brightness step on OLED.",
            30, TweakLevel.Normal, ("None", 0), ("10 per second", 10), ("Default (30 per second)", 30), ("60 per second", 60)),
        T("vrrCursorMarginUs", GPointer, "Gap before the next game frame",
            "A pointer refresh is only added when the next game frame is further away than this.",
            1500, TweakLevel.Normal, ("0.5 ms", 500), ("Default (1.5 ms)", 1500), ("3 ms", 3000), ("6 ms", 6000)),

        T("enableVrrFlipMetering", GExperimental, "Even pacing of generated frames",
            "Spreads frames from DLSS Frame Generation evenly. Off uses the ordinary path.",
            3, TweakLevel.Experimental, ("On (default)", 3), ("Only if the game counts", 1), ("Off", 0)),
        T("vrrSmartDetection", GExperimental, "Fixed refresh for chaotic frame times",
            "When the driver sees very slow or very uneven frames it holds a fixed refresh rate instead of following each frame.",
            0, TweakLevel.Experimental, ("Off (default)", 0), ("For very slow frames", 5), ("For uneven frames", 6), ("For both", 7)),
    ];

    // ------------------------------------------------------------ reading (no admin rights needed)

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);

    /// <summary>NVIDIA display adapters that are present: PnP instance ID and the driver's registry key (below HKLM).</summary>
    public static List<(string InstanceId, string Key)> Adapters()
    {
        var list = new List<(string, string)>();
        using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
        foreach (var dev in pci?.GetSubKeyNames() ?? [])
        {
            if (!dev.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)) continue;
            using var dk = pci!.OpenSubKey(dev);
            foreach (var inst in dk?.GetSubKeyNames() ?? [])
            {
                using var ik = dk!.OpenSubKey(inst);
                if (ik?.GetValue("Driver") is not string drv || !drv.StartsWith(DisplayClass, StringComparison.OrdinalIgnoreCase)) continue;
                var id = $@"PCI\{dev}\{inst}";
                if (CM_Locate_DevNodeW(out _, id, 0) == 0) list.Add((id, ClassKey + drv));   // fails for cards that were removed
            }
        }
        return list;
    }

    /// <summary>Values set now; a missing name means NVIDIA's default.</summary>
    public static Dictionary<string, uint> Read()
    {
        var d = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (Adapters().Select(a => a.Key).FirstOrDefault() is not { } key) return d;
        using var k = Registry.LocalMachine.OpenSubKey(key);
        foreach (var t in All)
            if (k?.GetValue(t.Name) is { } v)
                d[t.Name] = v switch { int i => unchecked((uint)i), byte[] { Length: 4 } b => BitConverter.ToUInt32(b), _ => t.Default };
        return d;
    }

    static HashSet<string>? _known;

    /// <summary>Which of the values the installed driver contains (looks for their names in the driver file). Call it off the UI thread.</summary>
    public static HashSet<string> KnownToDriver()
    {
        if (_known != null) return _known;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
            var path = (svc?.GetValue("ImagePath") as string ?? "").Replace(@"\SystemRoot", win, StringComparison.OrdinalIgnoreCase);
            if (!Path.IsPathRooted(path)) path = Path.Combine(win, path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int Chunk = 4 << 20, Overlap = 256;   // the overlap catches names that straddle two chunks
            var buf = new byte[Chunk + Overlap];
            var left = All.Select(t => (t.Name, Bytes: Encoding.Unicode.GetBytes(t.Name + "\0"))).ToList();
            int keep = 0;
            while (left.Count > 0)
            {
                int n = fs.ReadAtLeast(buf.AsSpan(keep, Chunk), Chunk, throwOnEndOfStream: false);
                if (n == 0) break;
                var span = buf.AsSpan(0, keep + n);
                for (int i = left.Count - 1; i >= 0; i--)
                    if (span.IndexOf(left[i].Bytes) >= 0) { found.Add(left[i].Name); left.RemoveAt(i); }
                keep = Math.Min(Overlap, span.Length);
                span[^keep..].CopyTo(buf);
            }
        }
        catch (Exception ex) { Log.Write("Could not look into the NVIDIA driver: " + ex.Message); return found; }
        return _known = found;
    }

    // ------------------------------------------------------------ writing (elevated copy)

    public const string ElevatedArg = "--nv-apply", RestartArg = "--restart-driver";
    const int ExitOk = 0, ExitBadArgs = 2, ExitNoAdapter = 3, ExitWrite = 4, ExitRestart = 5, ExitReboot = 6;

    /// <summary>"name=value;name=default" to a list. Null when anything isn't one of the offered choices.</summary>
    public static List<(NvTweak Tweak, uint? Value)>? Parse(string changes)
    {
        var list = new List<(NvTweak, uint?)>();
        foreach (var part in changes.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=');
            if (kv.Length != 2 || All.FirstOrDefault(t => t.Name == kv[0]) is not { } t) return null;
            if (kv[1] == "default") { list.Add((t, null)); continue; }
            if (!uint.TryParse(kv[1], out uint v) || t.Choices.All(c => c.Value != v)) return null;
            list.Add((t, v));
        }
        return list;
    }

    /// <summary>Runs in the elevated copy. The registry key is looked up here, never taken from the command line.</summary>
    public static int RunElevated(string[] args)
    {
        int i = Array.IndexOf(args, ElevatedArg);
        if (i < 0 || i + 1 >= args.Length || Parse(args[i + 1]) is not { } changes) return ExitBadArgs;
        var adapters = Adapters();
        if (adapters.Count == 0) return ExitNoAdapter;
        try
        {
            foreach (var (_, key) in adapters)
            {
                using var k = Registry.LocalMachine.OpenSubKey(key, writable: true) ?? throw new IOException("Driver key not found");
                foreach (var (t, v) in changes)
                {
                    if (v is uint u && u != t.Default) k.SetValue(t.Name, unchecked((int)u), RegistryValueKind.DWord);
                    else k.DeleteValue(t.Name, throwOnMissingValue: false);   // no value = NVIDIA's default
                }
            }
        }
        catch { return ExitWrite; }

        if (!args.Contains(RestartArg)) return ExitOk;
        bool reboot = false;
        foreach (var (id, _) in adapters)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe")) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("/restart-device");
            psi.ArgumentList.Add(id);
            using var p = Process.Start(psi);
            if (p == null || !p.WaitForExit(60000)) return ExitRestart;
            if (p.ExitCode == 3010) reboot = true;
            else if (p.ExitCode != 0) return ExitRestart;
        }
        return reboot ? ExitReboot : ExitOk;
    }

    /// <summary>Asks Windows for admin rights and writes the values (null = NVIDIA's default).</summary>
    public static async Task<(bool Ok, string Message)> Apply(IReadOnlyDictionary<string, uint?> changes, bool restartDriver)
    {
        var text = string.Join(';', changes.Select(c => $"{c.Key}={(c.Value is uint v ? v.ToString() : "default")}"));
        if (Parse(text) == null) return (false, "One of the values isn't allowed.");
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        psi.ArgumentList.Add(ElevatedArg);
        psi.ArgumentList.Add(text);
        if (restartDriver) psi.ArgumentList.Add(RestartArg);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return (false, "Couldn't start the admin step");
            await p.WaitForExitAsync();
            Log.Write($"NVIDIA driver values {text}{(restartDriver ? " + driver restart" : "")} -> exit {p.ExitCode}");
            return p.ExitCode switch
            {
                ExitOk => (true, restartDriver ? "Applied, the driver was restarted" : "Saved. It takes effect after the next PC restart"),
                ExitReboot => (true, "Saved. Restart the PC to finish"),
                ExitRestart => (true, "Saved, but the driver couldn't be restarted. Restart the PC to finish"),
                ExitNoAdapter => (false, "No NVIDIA card found"),
                _ => (false, "The values couldn't be written"),
            };
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, "Cancelled, nothing was changed"); }
        catch (Exception ex) { Log.Write("Admin step failed: " + ex.Message); return (false, ex.Message); }
    }
}

/// <summary>Works out below which frame rate the driver shows frames more than once, for the explanation on the page.</summary>
public static class LfcMath
{
    /// <summary>How many times each frame is shown at a steady frame rate, coming from <paramref name="current"/> times.</summary>
    public static int Repeats(double fps, int current, double maxHz, double minHz, uint split)
    {
        double shortest = 1 / maxHz, longest = 1 / minHz, middle = (shortest + longest) / 2, best = double.MaxValue;
        bool lowest = (split & 0x10000) != 0, sticky = (split & 0x20000) == 0;
        int pick = 1;
        for (int n = 1; n <= 64; n++)
        {
            double t = 1 / fps / n;
            if (t < shortest) break;
            if (t > longest) continue;
            if (lowest) return n;
            double off = Math.Abs(t - middle) * (sticky && n == current ? (split & 0xFF) / 100.0 : 1);
            if (off < best) { best = off; pick = n; }
        }
        return pick;
    }

    /// <summary>Frame rate below which doubling starts, coming from a higher one.</summary>
    public static double DoublesBelow(double maxHz, double minHz, uint split)
    {
        for (double fps = maxHz; fps > 10; fps -= 0.1) if (Repeats(fps, 1, maxHz, minHz, split) > 1) return fps;
        return minHz;
    }
}
