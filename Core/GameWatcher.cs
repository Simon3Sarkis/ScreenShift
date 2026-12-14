using System.Runtime.InteropServices;
using ScreenShift.Native;

namespace ScreenShift.Core;

/// <summary>
/// Watches for games from the list starting and closing (once a second, a cheap process snapshot, no hooks or admin),
/// and spots unknown apps that go fullscreen with a 3D renderer so they can be added to the list by themselves.
/// Events are raised on a thread-pool thread; subscribers marshal to the UI thread.
/// Starting HDR when the game's process appears (not when its window goes fullscreen) matters: most games only
/// check for HDR while starting up, so it has to be on before their first frame.
/// </summary>
public static unsafe class GameWatcher
{
    const int PollMs = 1000, StopGraceMs = 4000, DetectTicks = 3;

    /// <summary>(rule, GDI name of the screen the game is on if known yet)</summary>
    public static event Action<GameRule, string?>? Started;
    public static event Action<GameRule>? Stopped;
    /// <summary>(exe file name, full path, GDI name of its screen) for an unknown fullscreen 3D app.</summary>
    public static event Action<string, string, string>? FullscreenDetected;
    /// <summary>True when a fullscreen video player (or fullscreen browser playing audio) is active.</summary>
    public static event Action<bool>? VideoRunningChanged;

    static Timer? _timer;
    static Func<AppSettings>? _settings;
    static readonly Dictionary<string, long> _running = new(StringComparer.OrdinalIgnoreCase);   // exe -> last seen tick
    static readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);              // rule keys currently "on"
    static readonly HashSet<string> _rejected = new(StringComparer.OrdinalIgnoreCase);            // checked, not a game (this session)
    static string? _candidate; static int _candidateTicks;
    static bool _videoRunning;
    static int _busy;

    /// <summary>Dedicated video players that often play HDR movies fullscreen.</summary>
    static readonly HashSet<string> VideoPlayers = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc.exe", "mpv.exe", "mpc-hc64.exe", "mpc-hc.exe", "mpc-be64.exe", "potplayermini64.exe", "potplayer.exe",
        "kodi.exe", "plex.exe", "plex htpc.exe", "jellyfinmediaplayer.exe", "wmplayer.exe", "microsoft.media.player.exe",
        "video.ui.exe", "netflix.exe", "stremio.exe", "powerdvd.exe",
    };

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe", "arc.exe",
    };

    /// <summary>True while a fullscreen video player (or fullscreen browser with audio) is active.</summary>
    public static bool VideoRunning => _videoRunning;

    /// <summary>Exes that are fullscreen a lot but aren't games: browsers, video players, presentations, calls.</summary>
    static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe", "arc.exe", "iexplore.exe",
        "vlc.exe", "mpv.exe", "mpc-hc64.exe", "mpc-hc.exe", "mpc-be64.exe", "potplayermini64.exe", "potplayer.exe", "kodi.exe", "plex.exe",
        "plex htpc.exe", "jellyfinmediaplayer.exe", "wmplayer.exe", "microsoft.media.player.exe", "video.ui.exe", "netflix.exe", "spotify.exe",
        "powerpnt.exe", "teams.exe", "ms-teams.exe", "zoom.exe", "discord.exe", "obs64.exe", "obs32.exe", "steamwebhelper.exe",
        "explorer.exe", "applicationframehost.exe", "lockapp.exe", "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe",
        "screenshift.exe", "mstsc.exe", "msrdc.exe", "vmconnect.exe", "parsecd.exe", "moonlight.exe", "sunshine.exe", "iptvnator.exe",
        "photos.exe", "microsoft.photos.exe", "acrobat.exe", "acrord32.exe", "winword.exe", "excel.exe", "code.exe", "devenv.exe",
    };

    static readonly string[] GraphicsDlls = ["d3d9.dll", "d3d10.dll", "d3d10_1.dll", "d3d11.dll", "d3d12.dll", "vulkan-1.dll", "opengl32.dll"];

    public static IReadOnlyCollection<string> ActiveGames { get { lock (_active) return _active.ToList(); } }

    public static void Start(Func<AppSettings> settings)
    {
        _settings = settings;
        _timer ??= new Timer(_ => Tick(), null, 1500, PollMs);
    }

    public static void Stop() { _timer?.Dispose(); _timer = null; }

    /// <summary>Master switch turned off: end every running game session (puts HDR/profiles back).</summary>
    public static void EndAll()
    {
        List<string> ended;
        lock (_active) { ended = _active.ToList(); _active.Clear(); }
        var s = _settings?.Invoke();
        foreach (var exe in ended)
            if (s?.Games.FirstOrDefault(g => RuleKey(g).Equals(exe, StringComparison.OrdinalIgnoreCase)) is { } rule) Stopped?.Invoke(rule);
    }

    static string RuleKey(GameRule r) => !string.IsNullOrWhiteSpace(r.Path) ? r.Path : r.Exe;

    static bool MatchesPath(GameRule rule, Dictionary<string, List<uint>> procs)
    {
        if (string.IsNullOrWhiteSpace(rule.Path)) return true;
        if (!procs.TryGetValue(rule.Exe, out var pids)) return false;
        bool anyReadable = false;
        foreach (var pid in pids)
        {
            var p = ProcessPath(pid);
            if (p.Length == 0) continue;   // anti-cheat / elevated process: can't read path, fall back to exe match
            anyReadable = true;
            if (p.Equals(rule.Path, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return !anyReadable;
    }

    static void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var s = _settings?.Invoke();
            bool watchVideo = s != null && s.HdrTunes.Any(t => t is { Enabled: true, PauseInVideo: true } && t.Gamma != HdrTuning.SdrGamma.Windows);
            if (s == null || !(s.GameHdr || watchVideo || s.HdrTunes.Any(t => t is { Enabled: true, GammaInGames: false } && t.Gamma != HdrTuning.SdrGamma.Windows))) return;
            long now = Environment.TickCount64;

            var procs = RunningProcesses();
            foreach (var exe in procs.Keys) _running[exe] = now;
            foreach (var stale in _running.Where(kv => now - kv.Value > 60_000).Select(kv => kv.Key).ToList()) _running.Remove(stale);

            // Rules: started / stopped (match by full path when saved, so generic exe names don't collide)
            var fg = Foreground();
            foreach (var rule in s.Games.ToList())
            {
                if (!rule.Enabled || rule.Exe.Length == 0) continue;
                bool seen = _running.TryGetValue(rule.Exe, out long last);
                bool running = seen && now - last < PollMs * 2 && MatchesPath(rule, procs);
                if (running) _running[RuleKey(rule)] = now;
                else _running.TryGetValue(RuleKey(rule), out last);
                bool wasActive;
                lock (_active) wasActive = _active.Contains(RuleKey(rule));
                if (running && !wasActive)
                {
                    lock (_active) _active.Add(RuleKey(rule));
                    Log.Write($"Game started: {rule.Name} ({rule.Exe})");
                    Started?.Invoke(rule, fg?.Exe.Equals(rule.Exe, StringComparison.OrdinalIgnoreCase) == true ? fg.Value.Gdi : null);
                }
                else if (!running && wasActive && (last == 0 || now - last > StopGraceMs))   // grace: launchers that restart the game
                {
                    lock (_active) _active.Remove(RuleKey(rule));
                    Log.Write($"Game closed: {rule.Name} ({rule.Exe})");
                    Stopped?.Invoke(rule);
                }
            }

            // Fullscreen HDR video detection (video players, or fullscreen browser playing audio)
            bool vid = watchVideo && fg is { } vf && (VideoPlayers.Contains(vf.Exe) || (Browsers.Contains(vf.Exe) && AudioMeter.Peak() > 0.0005f));
            if (vid != _videoRunning)
            {
                _videoRunning = vid;
                Log.Write(vid ? $"Fullscreen video detected ({fg?.Exe}): pausing HDR desktop curve" : "Fullscreen video ended");
                VideoRunningChanged?.Invoke(vid);
            }

            // Learning: an unknown app that stays fullscreen with a 3D renderer for a few seconds
            if (s.GameHdr && s.GameAutoDetect && fg is { } f && IsCandidate(f, s))
            {
                if (_candidate == f.Exe) _candidateTicks++;
                else { _candidate = f.Exe; _candidateTicks = 1; }
                if (_candidateTicks == DetectTicks)
                {
                    if (UsesGraphics(f.Pid))
                    {
                        Log.Write($"Fullscreen game detected: {f.Exe} ({f.Path})");
                        FullscreenDetected?.Invoke(f.Exe, f.Path, f.Gdi);
                    }
                    else _rejected.Add(f.Exe);
                }
            }
            else { _candidate = null; _candidateTicks = 0; }
        }
        catch (Exception ex) { Log.Write("Game watcher: " + ex.Message); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    static bool IsCandidate((string Exe, string Path, string Gdi, uint Pid) f, AppSettings s)
    {
        if (NotGames.Contains(f.Exe) || _rejected.Contains(f.Exe)) return false;
        if (s.GameIgnore.Contains(f.Exe, StringComparer.OrdinalIgnoreCase)) return false;
        if (s.Games.Any(g => g.Exe.Equals(f.Exe, StringComparison.OrdinalIgnoreCase))) return false;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (f.Path.Length > 0 && f.Path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return false;   // Windows' own apps
        // Windows itself says a fullscreen app is running (2 = busy/borderless, 3 = exclusive D3D fullscreen)
        return Win32.SHQueryUserNotificationState(out int q) == 0 && q is 2 or 3;
    }

    /// <summary>The foreground window, if it covers its whole screen: exe, path, screen GDI name, pid.</summary>
    static (string Exe, string Path, string Gdi, uint Pid)? Foreground()
    {
        var h = GetForegroundWindow();
        if (h == 0 || h == GetShellWindow() || h == GetDesktopWindow()) return null;
        if (!Win32.GetWindowRect(h, out var r)) return null;
        var mon = MonitorFromWindow(h, 2);
        var mi = new MONITORINFOEXW { cbSize = sizeof(MONITORINFOEXW) };
        if (mon == 0 || !Win32.GetMonitorInfoW(mon, ref mi)) return null;
        var m = mi.rcMonitor;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return null;   // not fullscreen
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var path = ProcessPath(pid);
        if (path.Length == 0) return null;
        return (System.IO.Path.GetFileName(path), path, new string(mi.szDevice), pid);
    }

    public static string ProcessPath(uint pid)
    {
        var hp = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid);
        if (hp == 0) return "";
        try
        {
            var buf = stackalloc char[1024];
            int len = 1024;
            return QueryFullProcessImageNameW(hp, 0, buf, ref len) ? new string(buf, 0, len) : "";
        }
        finally { CloseHandle(hp); }
    }

    /// <summary>Has the process loaded Direct3D, Vulkan or OpenGL? Anti-cheat-protected games refuse to be asked: count those as games.</summary>
    static bool UsesGraphics(uint pid)
    {
        var snap = CreateToolhelp32Snapshot(0x8 | 0x10 /*SNAPMODULE | SNAPMODULE32*/, pid);
        if (snap == -1 || snap == 0) return true;
        try
        {
            var e = new MODULEENTRY32W { dwSize = (uint)sizeof(MODULEENTRY32W) };
            for (bool ok = Module32FirstW(snap, ref e); ok; ok = Module32NextW(snap, ref e))
            {
                var name = new string(e.szModule);
                if (GraphicsDlls.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        finally { CloseHandle(snap); }
    }

    /// <summary>File names of every running process (one cheap snapshot).</summary>
    public static HashSet<string> RunningExes() => new(RunningProcesses().Keys, StringComparer.OrdinalIgnoreCase);

    static Dictionary<string, List<uint>> RunningProcesses()
    {
        var map = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        var snap = CreateToolhelp32Snapshot(0x2 /*SNAPPROCESS*/, 0);
        if (snap == -1 || snap == 0) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
            {
                var name = new string(e.szExeFile);
                if (!map.TryGetValue(name, out var list)) map[name] = list = [];
                list.Add(e.th32ProcessID);
            }
        }
        finally { CloseHandle(snap); }
        return map;
    }

    // ---- native
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID; public nuint th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase; public uint dwFlags; public fixed char szExeFile[260];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MODULEENTRY32W
    {
        public uint dwSize, th32ModuleID, th32ProcessID, GlblcntUsage, ProccntUsage; public nint modBaseAddr; public uint modBaseSize; public nint hModule;
        public fixed char szModule[256]; public fixed char szExePath[260];
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll")] static extern bool Process32FirstW(nint snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool Process32NextW(nint snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool Module32FirstW(nint snap, ref MODULEENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool Module32NextW(nint snap, ref MODULEENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool QueryFullProcessImageNameW(nint proc, uint flags, char* buf, ref int size);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
