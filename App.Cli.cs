using System.Runtime.InteropServices;
using ScreenShift.Core;
using ScreenShift.Native;
using ScreenShift.UI;

namespace ScreenShift;

/// <summary>
/// Command line, for Stream Deck buttons, Steam/Playnite launch scripts and shortcuts:
///   ScreenShift.exe --apply "LG OLED only"     ScreenShift.exe --hdr toggle      ScreenShift.exe --brightness 40 Dell
/// If ScreenShift is already running, the command is handed to it (WM_COPYDATA) and this copy exits at once.
/// </summary>
public partial class App
{
    const nuint CopyDataTag = 0x53534346;   // "SSCF"

    static readonly string[] Commands = ["--apply", "--cycle", "--hdr", "--game-hdr", "--blackout", "--screens-off", "--emergency", "--brightness", "--taskbar", "--screensaver", "--hdr-tuning", "--hdr-preset", "--hdr-gamma", "--sdr-white", "--oled-text"];

    public static string? CommandOf(string[] args)
    {
        int i = Array.FindIndex(args, a => Commands.Contains(a, StringComparer.OrdinalIgnoreCase));
        return i < 0 ? null : string.Join("\u001F", args.Skip(i));   // unit separator keeps quoted names intact
    }

    /// <summary>Hands a command to the running copy. True if it took it.</summary>
    static unsafe bool SendToRunning(nint hwnd, string command)
    {
        fixed (char* p = command)
        {
            var cds = new COPYDATASTRUCT { dwData = CopyDataTag, cbData = (uint)((command.Length + 1) * 2), lpData = (nint)p };
            return Win32.SendMessageW(hwnd, 0x004A /*WM_COPYDATA*/, 0, (nint)(&cds)) != 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct COPYDATASTRUCT { public nuint dwData; public uint cbData; public nint lpData; }

    /// <summary>Runs a command (UI thread).</summary>
    public void RunCommand(string command)
    {
        var a = command.Split('\u001F');
        string verb = a[0].ToLowerInvariant(), arg = a.Length > 1 ? a[1] : "";
        Log.Write($"Command: {string.Join(' ', a)}");
        bool? OnOff(bool current) => arg.ToLowerInvariant() switch { "on" or "1" or "true" => true, "off" or "0" or "false" => false, _ => !current };

        switch (verb)
        {
            case "--apply":
                var p = Settings.Profiles.FirstOrDefault(x => x.Name.Equals(arg, StringComparison.OrdinalIgnoreCase))
                        ?? (int.TryParse(arg, out int n) && n >= 1 && n <= Settings.Profiles.Count ? Settings.Profiles[n - 1] : null)
                        ?? Settings.Profiles.FirstOrDefault(x => x.Name.Contains(arg, StringComparison.OrdinalIgnoreCase));
                if (p == null) { Osd.Show($"No profile called \"{arg}\"", Osd.Error, seconds: 4); return; }
                _ = ApplyProfile(p);
                break;
            case "--cycle": CycleProfile(); break;
            case "--hdr": SetHdrNow(OnOff(Hdr.AnyOn) == true); break;
            case "--game-hdr": SetGameHdr(OnOff(Settings.GameHdr) == true); break;
            case "--taskbar": SetTaskbarAutoHide(OnOff(Taskbar.AutoHide) == true); break;
            case "--screensaver": SetScreensaver(OnOff(Screensaver.IsBlankOn) == true); break;
            case "--hdr-tuning": SetHdrTuning(OnOff(HdrTuningOn) == true); break;
            case "--hdr-preset": ApplyHdrPreset(arg); break;
            case "--hdr-gamma": SetHdrGammaPaused(OnOff(!Core.HdrTuning.HdrTuner.PauseSdrCurve) != true); break;
            case "--sdr-white":
                if (!int.TryParse(arg, out int nits)) { Osd.Show("SDR white needs nits (80-480), e.g. --sdr-white 200", Osd.Error); return; }
                int clamped = Math.Clamp(nits, 80, 480);
                Task.Run(() => { foreach (var t in Core.HdrTuning.HdrTuner.Targets().Where(x => x.On)) Core.HdrTuning.HdrTuner.SetSdrWhite(t, clamped); });
                ApplyPictureSoon();
                Osd.Show($"SDR brightness {clamped} nits", Osd.Brightness);
                break;
            case "--oled-text": SetOledText(OnOff(Settings.OledText.Enabled) == true); break;
            case "--blackout": Engine.ToggleBlackout(); break;
            case "--screens-off": ScreenPower.SleepDisplays(); break;
            case "--emergency": Emergency(); break;
            case "--brightness":
                if (!int.TryParse(arg, out int pct)) { Osd.Show("Brightness needs a number, e.g. --brightness 40", Osd.Error); return; }
                string which = a.Length > 2 ? a[2] : "";
                Task.Run(() =>
                {
                    var mons = Ddc.Cached.Count > 0 ? Ddc.Cached : Ddc.Scan();
                    foreach (var m in mons.Where(m => m.Brightness >= 0 && (which.Length == 0 || m.Name.Contains(which, StringComparison.OrdinalIgnoreCase))))
                        Ddc.SetBrightness(m, (int)Math.Round(Math.Clamp(pct, 0, 100) / 100.0 * m.BrightnessMax));
                });
                Osd.Show($"Brightness {Math.Clamp(pct, 0, 100)}%", Osd.Brightness);
                break;
        }
    }
}
