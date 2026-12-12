using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ScreenShift.Core;

/// <summary>
/// Windows' own screensaver, set to the built-in Blank one (scrnsave.scr): every screen goes pure black after the
/// timeout, even when ScreenShift isn't running. Uses the same settings the classic "Screen saver settings" dialog writes.
/// </summary>
public static class Screensaver
{
    const uint SPI_SETSCREENSAVETIMEOUT = 0x000F, SPI_SETSCREENSAVEACTIVE = 0x0011, SPI_SETSCREENSAVESECURE = 0x0077;
    const uint SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;
    const string DesktopKey = @"Control Panel\Desktop";
    const string PolicyKey = @"Software\Policies\Microsoft\Windows\Control Panel\Desktop";

    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfoW(uint action, uint param, nint pv, uint flags);

    public static string BlankPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "scrnsave.scr");

    static string? Current
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(DesktopKey); return k?.GetValue("SCRNSAVE.EXE") as string; }
    }

    static bool Active
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(DesktopKey); return (k?.GetValue("ScreenSaveActive") as string) == "1"; }
    }

    /// <summary>True when the Blank screensaver is set and turned on.</summary>
    public static bool IsBlankOn => Active && Current is { Length: > 0 } c && Path.GetFileName(c).Equals("scrnsave.scr", StringComparison.OrdinalIgnoreCase);

    /// <summary>Some other screensaver (Photos, 3D Text, a game's) is set and on.</summary>
    public static string? OtherName => Active && Current is { Length: > 0 } c && !IsBlankOn ? Path.GetFileNameWithoutExtension(c) : null;

    /// <summary>Set by an administrator or work policy, so changes here won't stick.</summary>
    public static bool ManagedByPolicy
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(PolicyKey);
            return k != null && (k.GetValue("ScreenSaveActive") != null || k.GetValue("SCRNSAVE.EXE") != null || k.GetValue("ScreenSaveTimeOut") != null);
        }
    }

    public static int TimeoutMinutes
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(DesktopKey);
            return int.TryParse(k?.GetValue("ScreenSaveTimeOut") as string, out int s) && s > 0 ? Math.Max(1, s / 60) : 10;
        }
        set => SystemParametersInfoW(SPI_SETSCREENSAVETIMEOUT, (uint)Math.Clamp(value, 1, 999) * 60, 0, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
    }

    /// <summary>"On resume, display logon screen".</summary>
    public static bool LockOnResume
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(DesktopKey); return (k?.GetValue("ScreenSaverIsSecure") as string) == "1"; }
        set => SystemParametersInfoW(SPI_SETSCREENSAVESECURE, value ? 1u : 0u, 0, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
    }

    /// <summary>Turns the Blank screensaver on, or turns it off and puts back whatever was set before.</summary>
    public static void SetBlank(bool on, AppSettings settings)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(DesktopKey))
        {
            if (on)
            {
                if (!IsBlankOn) settings.ScreensaverPrevious = Active ? Current ?? "" : "";
                k.SetValue("SCRNSAVE.EXE", BlankPath, RegistryValueKind.String);
            }
            else
            {
                var prev = settings.ScreensaverPrevious;
                if (!string.IsNullOrEmpty(prev) && File.Exists(prev)) k.SetValue("SCRNSAVE.EXE", prev, RegistryValueKind.String);
                else k.DeleteValue("SCRNSAVE.EXE", false);   // "(None)" in the classic dialog
                settings.ScreensaverPrevious = null;
            }
        }
        bool keepActive = on || Current is { Length: > 0 };
        if (!SystemParametersInfoW(SPI_SETSCREENSAVEACTIVE, keepActive ? 1u : 0u, 0, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE))
            Log.Write("Screensaver: SPI_SETSCREENSAVEACTIVE failed " + Marshal.GetLastWin32Error());
        Log.Write($"Blank screensaver {(on ? "on" : "off")}, timeout {TimeoutMinutes} min");
    }

    /// <summary>Starts the screensaver right now (the "Preview" button).</summary>
    public static void Preview()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BlankPath, "/s") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { Log.Write("Screensaver preview failed: " + ex.Message); }
    }
}
