using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScreenShift.Core;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Native;

namespace ScreenShift.UI;

/// <summary>
/// Development aid ("--dev --livetest"): really switches HDR tuning, the measuring window and the OLED text fix on and off on the
/// main HDR screen, checks what Windows reports after each step, and puts everything back. Writes livetest.txt next to the exe.
/// </summary>
public static class LiveTest
{
    static readonly StringBuilder Out = new();
    static void Line(string s) { Out.AppendLine(s); File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "livetest.txt"), Out.ToString()); }
    static void Check(string name, bool ok, string detail = "") => Line($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? ": " + detail : "")}");

    static string[] OurFiles() => Directory.GetFiles(Path.Combine(Environment.SystemDirectory, @"spool\drivers\color"), "ScreenShift HDR *").Select(f => Path.GetFileName(f)!).ToArray();

    static string TextState()
    {
        var sb = new StringBuilder($"smoothing {OledText.SmoothingType}");
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Avalon.Graphics");
        foreach (var n in k?.GetSubKeyNames() ?? [])
        {
            using var d = k!.OpenSubKey(n);
            foreach (var v in d!.GetValueNames().Order()) sb.Append($", {n}.{v}={d.GetValue(v)}");
        }
        return sb.ToString();
    }

    public static async Task Run(App app)
    {
        await Task.Delay(4000);     // the start-up work of the app itself
        var main = Monitors.Enumerate().First(m => m.Primary).GdiName;
        var t = HdrTuner.Targets().FirstOrDefault(x => x.On && x.Gdi.Equals(main, StringComparison.OrdinalIgnoreCase)) ?? HdrTuner.Targets().FirstOrDefault(x => x.On);
        if (t == null) { Line("FAIL  no screen with HDR on"); app.ExitApp(); return; }

        string? profile = HdrTuner.ActiveProfile(t);
        double white = HdrTuner.SdrWhite(t);
        var limits = Dxgi.OutputLimits(t.Gdi);
        string text = TextState();
        Line($"Before: {t.Name}, profile {profile ?? "none"}, SDR white {white} nits, limits {limits}, {text}");

        int displayEvents = 0;
        app.DisplaysChanged += () => displayEvents++;
        var s = app.TuneFor(t);
        s.ResetLook();
        var o = App.Settings.OledText;
        try
        {
            // ---- tuning
            s.Enabled = true;
            var err = await app.ApplyTune(t);
            await Task.Delay(1500);
            var first = HdrTuner.ActiveProfile(t);
            Check("HDR tuning on", err == null && HdrTuner.IsOurs(first), err ?? first ?? "none");
            Check("old profile remembered", s.BaseProfile == profile, s.BaseProfile ?? "none");
            Check("games still get the same limits", Dxgi.OutputLimits(t.Gdi) == limits, $"{Dxgi.OutputLimits(t.Gdi)}");
            await Task.Delay(2500);

            s.Saturation = 40; s.PeakNits = 700; s.FullFrameNits = 500;
            err = await app.ApplyTune(t);
            await Task.Delay(1500);
            var second = HdrTuner.ActiveProfile(t);
            Check("live change swaps the profile", err == null && HdrTuner.IsOurs(second) && second != first, err ?? second ?? "none");
            Check("only one of our files is left", OurFiles().Length == 1, string.Join("; ", OurFiles()));
            Check("games get the new limits", Dxgi.OutputLimits(t.Gdi) is { } l && Math.Abs(l.Peak - 700) < 2 && Math.Abs(l.Full - 500) < 2, $"{Dxgi.OutputLimits(t.Gdi)}");
            s.Saturation = 0; s.PeakNits = s.FullFrameNits = 0;

            // ---- SDR brightness
            double other = white > 180 ? white - 40 : white + 40;
            bool set = HdrTuner.SetSdrWhite(t, other);
            await Task.Delay(800);
            Check("SDR brightness changes", set && Math.Abs(HdrTuner.SdrWhite(t) - other) < 2, $"asked {other}, got {HdrTuner.SdrWhite(t)}");
            HdrTuner.SetSdrWhite(t, white);
            await Task.Delay(800);
            Check("SDR brightness back", Math.Abs(HdrTuner.SdrWhite(t) - white) < 1, $"{HdrTuner.SdrWhite(t)}");

            // ---- measuring window
            HdrMeasureWindow.Open(t, s, app.MainWindow ?? new Window(), () => { });
            await Task.Delay(3000);
            Check("measuring window stays open", HdrMeasureWindow.Current != null);
            for (int i = 0; i < 3 && HdrMeasureWindow.Current is { } w; i++)
            {
                w.Go(i);
                await Task.Delay(1500);
                Shoot(t.Gdi, $"livetest-measure{i + 1}.png");
            }
            Check("measuring window survived all steps", HdrMeasureWindow.Current != null);
            HdrMeasureWindow.Current?.Close();
            await Task.Delay(2500);
            Check("tuning back after measuring", HdrTuner.IsOurs(HdrTuner.ActiveProfile(t)) && Dxgi.OutputLimits(t.Gdi) == limits, $"{HdrTuner.ActiveProfile(t)}, {Dxgi.OutputLimits(t.Gdi)}");

            // ---- text
            o.Enabled = true; o.Mode = TextFixMode.NoFringes; o.Weight = TextWeight.Strong; o.Screens = [];
            OledText.Update(o);
            Check("text fix on", OledText.SmoothingType == 1 && TextState().Contains("PixelStructure=0"), TextState());
        }
        catch (Exception ex) { Line("FAIL  " + ex); }
        finally
        {
            HdrMeasureWindow.Current?.Close();
            s.Enabled = false;
            await app.ApplyTune(t);
            HdrTuner.SetSdrWhite(t, white);
            o.Enabled = false;
            OledText.Update(o);
            app.SaveSettings();
            await Task.Delay(1500);
            Check("HDR profile restored", HdrTuner.ActiveProfile(t) == profile, HdrTuner.ActiveProfile(t) ?? "none");
            Check("no files left behind", OurFiles().Length == 0, string.Join("; ", OurFiles()));
            Check("limits restored", Dxgi.OutputLimits(t.Gdi) == limits, $"{Dxgi.OutputLimits(t.Gdi)}");
            Check("SDR brightness restored", Math.Abs(HdrTuner.SdrWhite(t) - white) < 1, $"{HdrTuner.SdrWhite(t)}");
            Check("text settings restored", TextState() == text, TextState());
            Line($"Display change events during the test: {displayEvents}");
            Line("DONE");
        }
        app.ExitApp();
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint op);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);

    static void Shoot(string gdi, string file)
    {
        var b = Monitors.Enumerate().First(m => m.GdiName == gdi).Bounds;
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, b.Width, b.Height), old = SelectObject(dc, bmp);
        BitBlt(dc, 0, 0, b.Width, b.Height, screen, b.Left, b.Top, 0x00CC0020);
        SelectObject(dc, old);
        var enc = new PngBitmapEncoder();
        var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        enc.Frames.Add(BitmapFrame.Create(new TransformedBitmap(src, new System.Windows.Media.ScaleTransform(0.4, 0.4))));
        using (var fs = File.Create(Path.Combine(AppContext.BaseDirectory, file))) enc.Save(fs);
        DeleteObject(bmp); DeleteDC(dc); ReleaseDC(0, screen);
    }
}
