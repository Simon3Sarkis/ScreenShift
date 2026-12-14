using System.Windows.Threading;
using ScreenShift.Core;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Core.Vrr;

namespace ScreenShift;

/// <summary>HDR tuning, variable refresh and the OLED text fix: puts the saved choices in place at start and whenever screens or HDR change.</summary>
public partial class App
{
    DispatcherTimer? _pictureTimer, _whiteTimer;
    public event Action? PictureChanged;

    void StartPicture()
    {
        _pictureTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => { _pictureTimer!.Stop(); _ = ApplyPicture(); }, Dispatcher);
        _pictureTimer.Stop();
        DisplaysChanged += ApplyPictureSoon;
        HdrChanged += ApplyPictureSoon;
        GameWatcher.VideoRunningChanged += vid => Dispatcher.BeginInvoke(() =>
        {
            HdrTuner.VideoRunning = vid;
            ApplyPictureSoon();
        });
        // The SDR curve depends on Windows' "SDR content brightness", and Windows doesn't announce when that slider moves.
        _whiteTimer = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) =>
        {
            if (!MeasuringHdr && _games.Count == 0 && !HdrTuner.VideoRunning && Settings.HdrTunes.Any(t => t is { Enabled: true, Gamma: not SdrGamma.Windows })) _ = ApplyPicture(withText: false);
        }, Dispatcher);
        ApplyPictureSoon();
    }

    /// <summary>True while the measuring window is open: the neutral profile must stay in place.</summary>
    public bool MeasuringHdr { get; set; }

    /// <summary>Waits for a burst of display changes to settle, then re-applies.</summary>
    public void ApplyPictureSoon()
    {
        _pictureTimer?.Stop();
        _pictureTimer?.Start();
    }

    async Task ApplyPicture(bool withText = true)
    {
        if (MeasuringHdr) return;
        HdrTuner.GameRunning = _games.Count > 0;
        HdrTuner.VideoRunning = GameWatcher.VideoRunning;
        var tunes = Settings.HdrTunes.ToArray();
        bool changed = await Task.Run(() => HdrTuner.ApplyAll(tunes) | (withText && OledText.Update(Settings.OledText)));
        if (changed) { SaveSettings(); PictureChanged?.Invoke(); }
    }

    /// <summary>Finds a built-in or user-saved HDR preset by name.</summary>
    public HdrLookPreset? FindHdrPreset(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Settings.HdrPresets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? HdrPresets.BuiltIn.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Applies a named HDR look preset to every active HDR screen and enables HDR tuning.</summary>
    public async void ApplyHdrPreset(string name)
    {
        var preset = FindHdrPreset(name);
        if (preset == null) { UI.Osd.Show($"No HDR preset called \"{name}\"", UI.Osd.Error, seconds: 3); return; }
        var screens = await Task.Run(() => HdrTuner.Targets().Where(t => t.Supported && t.DevicePath.Length > 0).ToList());
        if (screens.Count == 0) { UI.Osd.Show("No HDR screen is on", UI.Osd.Error); return; }
        string? err = null;
        foreach (var t in screens)
        {
            var s = TuneFor(t);
            s.ApplyLook(preset);
            s.Enabled = true;
            err ??= await ApplyTune(t);
        }
        UI.Osd.Show(err ?? $"HDR preset: {preset.Name}", err != null ? UI.Osd.Error : UI.Osd.Hdr, seconds: err != null ? 5 : 2);
        PictureChanged?.Invoke();
    }

    /// <summary>Quickly pauses or resumes the desktop SDR gamma curve (e.g. before watching an HDR movie).</summary>
    public void SetHdrGammaPaused(bool paused)
    {
        HdrTuner.PauseSdrCurve = paused;
        ApplyPictureSoon();
        UI.Osd.Show(paused ? "HDR desktop gamma curve paused" : "HDR desktop gamma curve active", UI.Osd.Hdr, seconds: 2);
        PictureChanged?.Invoke();
    }

    /// <summary>Per-screen refresh overrides live in the driver until the next mode change, so they're set again after each one.</summary>
    void StartVrr()
    {
        void Go() => Task.Delay(2000).ContinueWith(_ => { try { NvVrr.ApplyAll(Settings.VrrScreens.ToArray()); } catch (Exception ex) { Log.Write("VRR: " + ex.Message); } });
        DisplaysChanged += Go;
        HdrChanged += Go;
        Go();
    }

    public HdrTune TuneFor(HdrTarget t)
    {
        var s = Settings.HdrTunes.FirstOrDefault(x => x.DevicePath.Equals(t.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (s == null) Settings.HdrTunes.Add(s = new HdrTune { DevicePath = t.DevicePath });
        s.Name = t.Name;
        return s;
    }

    /// <summary>Puts one screen's tuning in place now. Returns null on success, else what went wrong.</summary>
    public async Task<string?> ApplyTune(HdrTarget t)
    {
        var s = TuneFor(t);
        HdrTuner.GameRunning = _games.Count > 0;
        string? err = null;
        await Task.Run(() => { if (s.Enabled) err = HdrTuner.Apply(t, s); else HdrTuner.Remove(t, s); });
        SaveSettings();
        return err;
    }

    /// <summary>Tray switch: tuning on or off for every HDR screen that has been set up.</summary>
    public async void SetHdrTuning(bool on)
    {
        var screens = await Task.Run(() => HdrTuner.Targets().Where(t => t.Supported && t.DevicePath.Length > 0).ToList());
        if (screens.Count == 0) { UI.Osd.Show("None of the screens that are on support HDR", UI.Osd.Error); return; }
        string? err = null;
        foreach (var t in screens) { TuneFor(t).Enabled = on; err ??= await ApplyTune(t); }
        UI.Osd.Show(err ?? (on ? "HDR tuning on" : "HDR tuning off"), err != null ? UI.Osd.Error : UI.Osd.Hdr, seconds: err != null ? 5 : 1.8);
        PictureChanged?.Invoke();
    }

    public bool HdrTuningOn => Settings.HdrTunes.Any(t => t.Enabled);

    public void SetOledText(bool on)
    {
        Settings.OledText.Enabled = on;
        bool changed = OledText.Update(Settings.OledText);
        SaveSettings();
        UI.Osd.Show(on ? "OLED text fix on. Restart open apps to see it everywhere" : "OLED text fix off" + (changed ? ". Restart open apps to see it everywhere" : ""), UI.Osd.Check, seconds: 3);
        PictureChanged?.Invoke();
    }
}
