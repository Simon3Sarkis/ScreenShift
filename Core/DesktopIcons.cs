using System.Runtime.InteropServices;
using Microsoft.Win32;
using ScreenShift.Native;

namespace ScreenShift.Core;

/// <summary>Toggles Windows desktop icons on or off (OLED burn-in protection against static shortcuts).</summary>
public static class DesktopIcons
{
    const uint WM_COMMAND = 0x0111;
    const nint ToggleIconsCmd = 0x7402;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint childAfter, string? cls, string? title);

    static nint FindDefView()
    {
        var progman = Win32.FindWindowW("Progman", null);
        var view = progman != 0 ? FindWindowExW(progman, 0, "SHELLDLL_DefView", null) : 0;
        if (view != 0) return view;
        nint worker = 0;
        while ((worker = FindWindowExW(0, worker, "WorkerW", null)) != 0)
        {
            view = FindWindowExW(worker, 0, "SHELLDLL_DefView", null);
            if (view != 0) return view;
        }
        return 0;
    }

    /// <summary>True when desktop icons are hidden.</summary>
    public static bool Hidden
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return k?.GetValue("HideIcons") is int v && v != 0;
        }
        set
        {
            if (Hidden == value) return;
            var view = FindDefView();
            if (view != 0) Win32.SendMessageW(view, WM_COMMAND, ToggleIconsCmd, 0);
            else
            {
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
                k.SetValue("HideIcons", value ? 1 : 0, RegistryValueKind.DWord);
            }
        }
    }
}
