using System.Windows.Threading;
using ScreenShift.Core;
using ScreenShift.Native;
using static ScreenShift.Native.DisplayConfigApi;

namespace ScreenShift;

/// <summary>Applies a profile by itself when exactly its screens become connected (dock, KVM, TV switched on).</summary>
public partial class App
{
    HashSet<string>? _connected;
    DispatcherTimer? _connectTimer;

    void StartConnectWatcher()
    {
        _connected = ConnectedScreens();
        // A screen that is plugged in or switched on can flicker on and off while it syncs: wait until it settles.
        _connectTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => { _connectTimer!.Stop(); CheckConnected(); }, Dispatcher);
        DisplaysChanged += () => { _connectTimer.Stop(); _connectTimer.Start(); };
    }

    /// <summary>Device paths of every screen that is connected and switched on (whether in use or not).</summary>
    public static HashSet<string> ConnectedScreens()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var (all, _) = Query(QDC_ALL_PATHS);
            foreach (var p in all)
            {
                if (p.targetInfo.targetAvailable == 0) continue;
                if (p.targetInfo.outputTechnology == 17 /*INDIRECT_VIRTUAL: streaming/VR virtual screens*/) continue;
                var dev = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id).DevicePath;
                if (dev.Length > 0) set.Add(dev);
            }
        }
        catch (Exception ex) { Log.Write("Connected screens lookup failed: " + ex.Message); }
        return set;
    }

    void CheckConnected()
    {
        var now = ConnectedScreens();
        if (_connected != null && now.SetEquals(_connected)) return;
        var added = _connected == null ? now : now.Except(_connected, StringComparer.OrdinalIgnoreCase).ToList().ToHashSet();
        _connected = now;
        Log.Write($"Connected screens changed: {now.Count} connected");
        if (!Settings.AutoSwitchOnConnect || added.Count == 0) return;   // only react to a screen arriving, never to one leaving

        var match = Settings.Profiles.FirstOrDefault(p => p.AutoApplyWhenConnected && p.Monitors.Count > 0
            && p.Monitors.Select(m => m.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(now));
        if (match == null || match.Id == Settings.LastProfileId) return;
        Log.Write($"Auto-applying '{match.Name}' because its screens are connected");
        _ = ApplyProfile(match);
    }
}
