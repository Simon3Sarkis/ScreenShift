using System.Runtime.InteropServices;

namespace ScreenShift.Core;

/// <summary>Real display sleep (the panels turn off, like after Windows' "turn off my screen" timeout), and that timeout itself.</summary>
public static class ScreenPower
{
    static readonly Guid VideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(nint root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(nint root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(nint root, ref Guid scheme);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint mem);

    /// <summary>Turns every screen off now. Any mouse move or key press turns them back on.</summary>
    public static void SleepDisplays()
    {
        // Wait for the click/key that triggered this to be released, or it would wake the screens at once.
        Task.Delay(700).ContinueWith(_ => Engine.SleepDisplays());
    }

    /// <summary>"When plugged in, turn off my screen after" in minutes (0 = never), for the active power plan.</summary>
    public static int OffAfterMinutes
    {
        get
        {
            if (!TryScheme(out var scheme)) return 0;
            Guid sub = VideoSubgroup, set = VideoIdle;
            return PowerReadACValueIndex(0, ref scheme, ref sub, ref set, out uint secs) == 0 ? (int)(secs / 60) : 0;
        }
        set
        {
            if (!TryScheme(out var scheme)) return;
            Guid sub = VideoSubgroup, set = VideoIdle;
            uint err = PowerWriteACValueIndex(0, ref scheme, ref sub, ref set, (uint)Math.Max(0, value) * 60);
            if (err == 0) err = PowerSetActiveScheme(0, ref scheme);
            if (err != 0)
            {
                Log.Write($"Screen-off timeout via API failed ({err}); using powercfg");
                RunPowercfg($"/change monitor-timeout-ac {Math.Max(0, value)}");
            }
        }
    }

    static bool TryScheme(out Guid scheme)
    {
        scheme = default;
        if (PowerGetActiveScheme(0, out var p) != 0 || p == 0) return false;
        scheme = Marshal.PtrToStructure<Guid>(p);
        LocalFree(p);
        return true;
    }

    static void RunPowercfg(string args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powercfg.exe", args) { CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(5000);
        }
        catch (Exception ex) { Log.Write("powercfg failed: " + ex.Message); }
    }
}
