using System.Diagnostics;
using ScreenShift.Core;
using ScreenShift.UI;

namespace ScreenShift;

/// <summary>Game mode: HDR on (and optionally another profile) while a game runs, everything put back when it closes.</summary>
public partial class App
{
    sealed class GameSession
    {
        public List<string> HdrScreens = [];      // device paths whose HDR we turned on
        public string? ProfileBefore;             // profile to go back to
        public bool SwitchedProfile;
        public string? HdrPreset;                 // per-game HDR preset active during this session
    }

    readonly Dictionary<string, GameSession> _games = new(StringComparer.OrdinalIgnoreCase);
    public event Action? GamesChanged;

    void StartGameWatcher()
    {
        GameWatcher.Started += (rule, gdi) => Dispatcher.BeginInvoke(() => _ = OnGameStarted(rule, gdi));
        GameWatcher.Stopped += rule => Dispatcher.BeginInvoke(() => _ = OnGameStopped(rule));
        GameWatcher.FullscreenDetected += (exe, path, gdi) => Dispatcher.BeginInvoke(() => OnGameDetected(exe, path, gdi));
        GameWatcher.Start(() => Settings);
    }

    public void NotifyGamesChanged() { SaveSettings(); GamesChanged?.Invoke(); }

    /// <summary>Every shortcut in use (profiles and app-wide), to avoid giving two things the same keys.</summary>
    public List<Hotkey> UsedHotkeys()
    {
        var s = Settings;
        var all = new List<Hotkey?> { s.BridgeToggleHotkey, s.CycleHotkey, s.EmergencyHotkey, s.BlackoutHotkey, s.IdleBlackoutToggleHotkey,
                                      s.TaskbarToggleHotkey, s.HdrHotkey, s.HdrTuningHotkey, s.GameHdrHotkey };
        all.AddRange(s.Profiles.Select(p => p.Hotkey));
        return all.OfType<Hotkey>().ToList();
    }

    public void SetGameHdr(bool on)
    {
        Settings.GameHdr = on;
        SaveSettings();
        if (!on) GameWatcher.EndAll();
        Osd.Show(on ? "Game HDR on: HDR turns on while a game runs" : "Game HDR off", Osd.Game, seconds: 2.5);
        GamesChanged?.Invoke();
    }

    /// <summary>Screens to turn HDR on for: the chosen ones, else the screen the game is on, else the main display.</summary>
    List<string> GameScreens(string? gdi)
    {
        if (Settings.GameHdrScreens.Count > 0) return [.. Settings.GameHdrScreens];
        var ids = Monitors.Identify();
        if (gdi != null && ids.TryGetValue(gdi, out var hit)) return [hit.DevicePath];
        var main = Monitors.Enumerate().FirstOrDefault(m => m.Primary);
        return main != null && ids.TryGetValue(main.GdiName, out var p) ? [p.DevicePath] : [];
    }

    async Task OnGameStarted(GameRule rule, string? gdi)
    {
        var session = new GameSession { HdrPreset = rule.HdrPreset };
        _games[rule.Exe] = session;

        // Apply per-game HDR look preset if assigned
        if (!string.IsNullOrWhiteSpace(rule.HdrPreset) && FindHdrPreset(rule.HdrPreset) is { } preset)
        {
            Core.HdrTuning.HdrTuner.ActiveGamePreset = preset;
            Log.Write($"Per-game HDR preset '{preset.Name}' active for {rule.Name}");
        }

        // Layout first: applying a profile restores that profile's own HDR state.
        if (Settings.GameHdr && rule.ProfileId != null && Settings.Profiles.FirstOrDefault(p => p.Id == rule.ProfileId) is { } profile && Settings.LastProfileId != profile.Id)
        {
            session.ProfileBefore = Settings.LastProfileId;
            session.SwitchedProfile = true;
            await ApplyProfile(profile, confirm: false);
        }

        if (Settings.GameHdr && rule.Hdr)   // with game HDR off, games are only watched to pause the HDR desktop curve
        {
            var screens = GameScreens(gdi);
            var changed = await Task.Run(() => Hdr.Set(true, screens));
            session.HdrScreens = changed.Select(c => c.DevicePath).ToList();
            if (changed.Count > 0)
            {
                Log.Write($"HDR on for {rule.Name}: {string.Join(", ", changed.Select(c => c.Name))}");
                Osd.Show($"HDR on for {rule.Name}", Osd.Hdr, seconds: 2.5);
            }
        }
        HdrChanged?.Invoke();
        GamesChanged?.Invoke();
    }

    async Task OnGameStopped(GameRule rule)
    {
        if (!_games.Remove(rule.Exe, out var session)) return;

        // Recompute active per-game HDR preset from any remaining running game (or clear back to desktop look)
        var nextPresetName = _games.Values.Select(g => g.HdrPreset).LastOrDefault(p => !string.IsNullOrWhiteSpace(p));
        Core.HdrTuning.HdrTuner.ActiveGamePreset = FindHdrPreset(nextPresetName);

        // Only turn HDR off on screens we turned on, and that no other running game still wants.
        var stillWanted = _games.Values.SelectMany(g => g.HdrScreens).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var off = session.HdrScreens.Where(p => !stillWanted.Contains(p)).ToList();
        if (off.Count > 0)
        {
            await Task.Delay(1500);   // let the game release the screen first, avoids a flicker storm
            await Task.Run(() => Hdr.Set(false, off));
            Log.Write($"HDR off after {rule.Name}");
            Osd.Show("HDR off", Osd.Hdr);
        }

        if (session.SwitchedProfile && session.ProfileBefore is { } back && Settings.Profiles.FirstOrDefault(p => p.Id == back) is { } prev
            && !_games.Values.Any(g => g.SwitchedProfile))
        {
            await ApplyProfile(prev, confirm: false);
        }
        HdrChanged?.Invoke();
        GamesChanged?.Invoke();
    }

    void OnGameDetected(string exe, string path, string gdi)
    {
        if (Settings.Games.Any(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))) return;
        var rule = new GameRule { Exe = exe, Path = path, Name = FriendlyName(path, exe), Learned = true };
        Settings.Games.Add(rule);
        SaveSettings();
        Log.Write($"Learned game {rule.Name} ({exe})");
        Osd.Show($"Added {rule.Name} to your games. HDR turns on whenever it starts. If it looks washed out, restart the game once.", Osd.Game, seconds: 6);
        GamesChanged?.Invoke();
        // The watcher picks the new rule up on its next tick and turns HDR on for the screen the game is on.
    }

    public static string FriendlyName(string? path, string exe)
    {
        try
        {
            if (path != null && File.Exists(path))
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                foreach (var n in new[] { v.ProductName, v.FileDescription })
                    if (!string.IsNullOrWhiteSpace(n) && n.Length < 60 && !n.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("BootstrapPackagedGame", StringComparison.OrdinalIgnoreCase)) return n.Trim();
            }
        }
        catch { }
        var name = Path.GetFileNameWithoutExtension(exe);
        foreach (var suffix in new[] { "-Win64-Shipping", "-WinGDK-Shipping", "_x64", "-Win64", "_DX12", "_DX11", "DX12", "64" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length) { name = name[..^suffix.Length]; break; }
        return name;
    }

    public bool IsGameRunning(string exe) => _games.ContainsKey(exe);
}
