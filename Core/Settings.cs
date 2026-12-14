using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WKey = System.Windows.Input.Key;
using System.Windows.Input;
using ScreenShift.Native;

namespace ScreenShift.Core;

public sealed class Hotkey
{
    public uint Modifiers { get; set; }   // MOD_* flags
    public uint Key { get; set; }         // virtual-key code

    public override string ToString()
    {
        var sb = new StringBuilder();
        if ((Modifiers & Win32.MOD_WIN) != 0) sb.Append("Win + ");
        if ((Modifiers & Win32.MOD_CONTROL) != 0) sb.Append("Ctrl + ");
        if ((Modifiers & Win32.MOD_ALT) != 0) sb.Append("Alt + ");
        if ((Modifiers & Win32.MOD_SHIFT) != 0) sb.Append("Shift + ");
        var k = KeyInterop.KeyFromVirtualKey((int)Key);
        sb.Append(k switch
        {
            >= WKey.D0 and <= WKey.D9 => ((char)('0' + (k - WKey.D0))).ToString(),
            >= WKey.NumPad0 and <= WKey.NumPad9 => "Num " + (k - WKey.NumPad0),
            WKey.OemPlus => "=", WKey.OemMinus => "-", WKey.OemComma => ",", WKey.OemPeriod => ".",
            WKey.Oem3 => "`", WKey.OemOpenBrackets => "[", WKey.Oem6 => "]", WKey.Oem5 => "\\",
            WKey.Oem1 => ";", WKey.OemQuotes => "'", WKey.OemQuestion => "/",
            WKey.Prior => "PageUp", WKey.Next => "PageDown",
            _ => k.ToString()
        });
        return sb.ToString();
    }

    public bool SameAs(Hotkey? o) => o != null && o.Modifiers == Modifiers && o.Key == Key;
}

public sealed class AdapterRef
{
    public ulong Luid { get; set; }
    public string DevicePath { get; set; } = "";
}

public sealed class MonitorRef
{
    public ulong AdapterLuid { get; set; }
    public uint TargetId { get; set; }
    public string Name { get; set; } = "";
    public string DevicePath { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double RefreshHz { get; set; }
    public bool HdrSupported { get; set; }
    public bool HdrEnabled { get; set; }
    public bool Primary => X == 0 && Y == 0;
}

public sealed class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Profile";
    public Hotkey? Hotkey { get; set; }
    public bool RestoreHdr { get; set; } = true;
    public string Paths { get; set; } = "";   // base64 DISPLAYCONFIG_PATH_INFO[]
    public string Modes { get; set; } = "";   // base64 DISPLAYCONFIG_MODE_INFO[]
    public List<AdapterRef> Adapters { get; set; } = [];
    public List<MonitorRef> Monitors { get; set; } = [];
    public DateTime Saved { get; set; } = DateTime.Now;

    // Extras applied together with the layout (all optional)
    /// <summary>Driver color settings per screen (bit depth, RGB/YCbCr, full/limited range).</summary>
    public List<ColorSetting> Colors { get; set; } = [];
    /// <summary>Sound output to switch to, by Windows endpoint ID. Null = leave sound alone.</summary>
    public string? AudioDeviceId { get; set; }
    public string? AudioDeviceName { get; set; }
    /// <summary>Taskbar auto-hide to set with this profile. Null = leave it alone.</summary>
    public bool? TaskbarAutoHide { get; set; }
    /// <summary>Apply this profile by itself when exactly its screens become connected (dock, TV switched on).</summary>
    public bool AutoApplyWhenConnected { get; set; }
    /// <summary>Optional HDR look preset to apply with this profile. Null = leave HDR tuning alone.</summary>
    public string? HdrPreset { get; set; }
    /// <summary>Optional Windows SDR content brightness (80-480 nits) to set with this profile. Null = leave alone.</summary>
    public int? SdrWhiteNits { get; set; }
    /// <summary>Optional DDC/CI monitor input switches (device path -> VCP 0x60 input code).</summary>
    public Dictionary<string, int> MonitorInputs { get; set; } = [];
}

/// <summary>Color output of one screen, set through the graphics driver.</summary>
public sealed class ColorSetting
{
    public string DevicePath { get; set; } = "";
    public string Name { get; set; } = "";
    public ColorFormat Format { get; set; } = ColorFormat.Auto;
    public ColorRange Range { get; set; } = ColorRange.Auto;
    public ColorDepth Depth { get; set; } = ColorDepth.Auto;
    public bool IsDefault => Format == ColorFormat.Auto && Range == ColorRange.Auto && Depth == ColorDepth.Auto;
}

public enum ColorFormat { Auto, Rgb, YCbCr444, YCbCr422, YCbCr420 }
public enum ColorRange { Auto, Full, Limited }
public enum ColorDepth { Auto, Bpc6, Bpc8, Bpc10, Bpc12, Bpc16 }

/// <summary>A game (or any app): what to do while it runs.</summary>
public sealed class GameRule
{
    /// <summary>File name of the exe, e.g. "Cyberpunk2077.exe". Matched without case.</summary>
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public bool Hdr { get; set; } = true;
    /// <summary>Profile to switch to while it runs (switches back afterwards). Null = keep the layout.</summary>
    public string? ProfileId { get; set; }
    /// <summary>Optional HDR look preset name to apply while this game runs (reverts when it closes). Null = keep desktop look.</summary>
    public string? HdrPreset { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Added automatically the first time it ran fullscreen.</summary>
    public bool Learned { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
}

/// <summary>Variable refresh on one screen (NVIDIA).</summary>
public sealed class VrrScreen
{
    public string DevicePath { get; set; } = "";
    public string Name { get; set; } = "";
    public bool VrrOff { get; set; }
    /// <summary>Never show a frame twice, even below the monitor's lowest refresh rate.</summary>
    public bool NoDoubling { get; set; }
    /// <summary>Lowest refresh rate to use. 0 = the monitor's own.</summary>
    public int MinHz { get; set; }
    public bool IsDefault => !VrrOff && !NoDoubling && MinHz == 0;
}

public enum BridgeMode { Proportional = 0, ScaledTop = 1, ScaledCenter = 2, ScaledBottom = 3 }

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public List<Profile> Profiles { get; set; } = [];

    public bool CursorBridge { get; set; } = true;
    public BridgeMode BridgeMode { get; set; } = BridgeMode.Proportional;
    public Hotkey? BridgeToggleHotkey { get; set; }
    public Hotkey? CycleHotkey { get; set; }
    public Hotkey? EmergencyHotkey { get; set; } = new() { Modifiers = Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_SHIFT, Key = 0x24 /* Home */ };

    public bool ConfirmAfterSwitch { get; set; } = true;
    public int ConfirmSeconds { get; set; } = 15;
    public bool ShowOsd { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public string Theme { get; set; } = "System";
    public string? LastProfileId { get; set; }

    // OLED care
    public bool IdleBlackout { get; set; }
    public int IdleBlackoutMinutes { get; set; } = 5;
    public List<string> BlackoutMonitors { get; set; } = [];   // monitor device paths; empty = all screens
    public bool BlackoutSkipWhenBusy { get; set; } = true;
    public Hotkey? BlackoutHotkey { get; set; }
    public Hotkey? IdleBlackoutToggleHotkey { get; set; }
    public Hotkey? TaskbarToggleHotkey { get; set; }
    public bool BlackoutSleepsScreens { get; set; }   // turn screens off (display sleep) instead of covering them with black
    /// <summary>Dim screens before full idle black-out kicks in (at half the timeout, restores instantly on input).</summary>
    public bool IdleDim { get; set; }
    public int IdleDimPercent { get; set; } = 20;

    // HDR and games
    public Hotkey? HdrHotkey { get; set; }
    public Hotkey? HdrTuningHotkey { get; set; }
    /// <summary>Master switch: turn HDR on (and switch profiles) while a game from the list runs.</summary>
    public bool GameHdr { get; set; }
    /// <summary>Add a game to the list by itself the first time it runs fullscreen.</summary>
    public bool GameAutoDetect { get; set; } = true;
    /// <summary>Screens that get HDR for games, by device path. Empty = the main display.</summary>
    public List<string> GameHdrScreens { get; set; } = [];
    public List<GameRule> Games { get; set; } = [];
    /// <summary>Apps never treated as games, even fullscreen (file names).</summary>
    public List<string> GameIgnore { get; set; } = [];
    public Hotkey? GameHdrHotkey { get; set; }

    // Windows screensaver (what it was before ScreenShift set the blank one)
    public string? ScreensaverPrevious { get; set; }

    // Picture: HDR tuning, variable refresh, text
    public List<HdrTuning.HdrTune> HdrTunes { get; set; } = [];
    public List<HdrTuning.HdrLookPreset> HdrPresets { get; set; } = [];
    public List<VrrScreen> VrrScreens { get; set; } = [];
    public OledTextSettings OledText { get; set; } = new();
    /// <summary>NVIDIA driver values as they were before ScreenShift first changed them (null = not set).</summary>
    public Dictionary<string, uint?> NvTweaksBefore { get; set; } = [];

    // Profile switching
    public bool AutoSwitchOnConnect { get; set; } = true;

    public bool AutoCheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    public string? NotifiedVersion { get; set; }
}

/// <summary>What "Back up profiles" writes: the profiles and the game list, to move to another PC or keep safe.</summary>
public sealed class ProfileBackup
{
    public int Version { get; set; } = 1;
    public string App { get; set; } = "ScreenShift";
    public DateTime Saved { get; set; } = DateTime.Now;
    public List<Profile> Profiles { get; set; } = [];
    public List<GameRule> Games { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ProfileBackup))]
internal partial class SettingsJson : JsonSerializerContext;

public static class SettingsStore
{
    /// <summary>"--dev": a development copy that runs next to the installed app, with its own settings folder, tray icon and mutex.</summary>
    public static readonly bool Dev = Environment.GetCommandLineArgs().Contains("--dev");
    static readonly string RealDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenShift");
    public static readonly string Dir = Dev ? RealDir + "-dev" : RealDir;
    static readonly string FilePath = Path.Combine(Dir, "settings.json");
    static readonly string BackupPath = Path.Combine(Dir, "settings.bak.json");
    static readonly object Gate = new();

    public static AppSettings Load()
    {
        if (Dev && !File.Exists(FilePath) && File.Exists(Path.Combine(RealDir, "settings.json")))
        {
            Directory.CreateDirectory(Dir);
            File.Copy(Path.Combine(RealDir, "settings.json"), FilePath);   // start from a copy of the real profiles
        }
        foreach (var p in new[] { FilePath, BackupPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var bytes = File.ReadAllBytes(p);
                var json = bytes.AsSpan();
                if (json.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) json = json[3..];   // tolerate Notepad's UTF-8 BOM
                var s = JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings);
                if (s != null)
                {
                    s.Profiles ??= []; s.BlackoutMonitors ??= []; s.Games ??= []; s.GameIgnore ??= []; s.GameHdrScreens ??= [];
                    s.HdrTunes ??= []; s.HdrPresets ??= []; s.VrrScreens ??= []; s.OledText ??= new(); s.NvTweaksBefore ??= [];
                    foreach (var p0 in s.Profiles) { p0.Colors ??= []; p0.MonitorInputs ??= []; }
                    return s;
                }
            }
            catch (Exception ex) { Log.Write($"Settings load failed ({Path.GetFileName(p)}): {ex.Message}"); }
        }
        return new AppSettings();
    }

    /// <summary>Atomic save: write temp file, keep a backup, then replace. A crash mid-write can never corrupt profiles.</summary>
    public static void Save(AppSettings s)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(s, SettingsJson.Default.AppSettings));
                if (File.Exists(FilePath)) File.Copy(FilePath, BackupPath, true);
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
        }
    }
}

public static class Log
{
    static readonly object Gate = new();
    static readonly string FilePath = Path.Combine(SettingsStore.Dir, "log.txt");

    public static void Write(string msg)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 256 * 1024) File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}");
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
