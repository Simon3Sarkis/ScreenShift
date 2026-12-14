using Microsoft.Win32;

namespace ScreenShift.Core.Vrr;

/// <summary>Windows' own switches under Settings > System > Display > Graphics. They apply to apps started afterwards.</summary>
public static class WindowsGraphics
{
    const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences", Value = "DirectXUserGlobalSettings";

    public static bool VariableRefresh { get => Get("VRROptimizeEnable"); set => Set("VRROptimizeEnable", value); }
    public static bool AutoHdr { get => Get("AutoHDREnable"); set => Set("AutoHDREnable", value); }
    public static bool WindowedOptimizations { get => Get("SwapEffectUpgradeEnable"); set => Set("SwapEffectUpgradeEnable", value); }

    static bool Get(string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return Pairs(k?.GetValue(Value) as string).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value == "1");
    }

    static void Set(string name, bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        k.SetValue(Value, With(k.GetValue(Value) as string, name, on));
        Log.Write($"Windows graphics setting {name}={on}");
    }

    static IEnumerable<(string Name, string Value)> Pairs(string? s) =>
        (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2).Select(p => (p[0], p[1]));

    /// <summary>Changes one entry of "A=0;B=1;" and leaves the others alone.</summary>
    public static string With(string? s, string name, bool on)
    {
        var list = Pairs(s).Where(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Append((name, on ? "1" : "0"));
        return string.Concat(list.Select(p => $"{p.Item1}={p.Item2};"));
    }
}
