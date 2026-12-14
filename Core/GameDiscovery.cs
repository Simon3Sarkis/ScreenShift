using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ScreenShift.Core;

public sealed record DiscoveredGame(string Name, string Exe, string Path, string Source);

/// <summary>Finds installed Steam and Epic games (read-only) so users can add them before first launch.</summary>
public static partial class GameDiscovery
{
    static readonly string[] IgnoreExeParts = ["unins", "crash", "report", "redist", "vcredist", "dxsetup", "setup", "updater", "helper", "launcher", "eac", "battleye", "easyanticheat", "unitycrashhandler", "ue4prereq", "ueprereq", "benchmark"];

    public static List<DiscoveredGame> Scan()
    {
        var found = new List<DiscoveredGame>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string path, string source)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            var exe = Path.GetFileName(path);
            if (!seen.Add(path)) return;
            found.Add(new DiscoveredGame(name.Trim(), exe, path, source));
        }

        ScanSteam(Add);
        ScanEpic(Add);
        return found.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void ScanSteam(Action<string, string, string> add)
    {
        try
        {
            var steamPath = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string
                         ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")?.GetValue("InstallPath") as string
                         ?? @"C:\Program Files (x86)\Steam";
            if (!Directory.Exists(steamPath)) return;

            var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (Match m in VdfPath().Matches(File.ReadAllText(vdf)))
                {
                    var p = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(p)) libs.Add(p);
                }
            }

            foreach (var lib in libs)
            {
                var appsDir = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(appsDir)) continue;
                foreach (var acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(acf);
                        var name = AcfField("name").Match(text).Groups[1].Value;
                        var dir = AcfField("installdir").Match(text).Groups[1].Value;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir)) continue;
                        if (name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase) || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Proton", StringComparison.OrdinalIgnoreCase) || name.Contains("Steam Linux", StringComparison.OrdinalIgnoreCase)) continue;
                        var fullDir = Path.Combine(appsDir, "common", dir);
                        if (FindMainExe(fullDir) is { } exe) add(name, exe, "Steam");
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { Log.Write("Steam scan failed: " + ex.Message); }
    }

    static void ScanEpic(Action<string, string, string> add)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    var name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                    var loc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null;
                    var exeRel = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(loc)) continue;
                    var full = !string.IsNullOrWhiteSpace(exeRel) ? Path.Combine(loc, exeRel) : FindMainExe(loc);
                    if (full != null && File.Exists(full)) add(name, full, "Epic");
                }
                catch { }
            }
        }
        catch (Exception ex) { Log.Write("Epic scan failed: " + ex.Message); }
    }

    /// <summary>Picks the most likely main game .exe in an install folder (prefers *-Win64-Shipping.exe or largest non-helper .exe).</summary>
    static string? FindMainExe(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        try
        {
            var exes = new List<(string Path, long Size, bool Shipping)>();
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { MaxRecursionDepth = 4, IgnoreInaccessible = true, RecurseSubdirectories = true }))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (IgnoreExeParts.Any(bad => name.Contains(bad, StringComparison.OrdinalIgnoreCase))) continue;
                var fi = new FileInfo(f);
                if (fi.Length < 128 * 1024) continue;
                bool ship = name.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase);
                exes.Add((f, fi.Length, ship));
            }
            return exes.OrderByDescending(x => x.Shipping).ThenByDescending(x => x.Size).FirstOrDefault().Path;
        }
        catch { return null; }
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();

    static Regex AcfField(string key) => new($"\"{key}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
}
