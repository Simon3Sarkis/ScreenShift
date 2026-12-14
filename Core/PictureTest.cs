using System.Text;
using ScreenShift.Core.HdrTuning;
using ScreenShift.Core.Vrr;

namespace ScreenShift.Core;

/// <summary>Self-test for HDR tuning, variable refresh and text: the maths, then what this PC reports. Nothing is changed.</summary>
static class PictureTest
{
    public static int Run(StringBuilder sb)
    {
        int fails = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) fails++;
            sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? ": " + detail : "")}");
        }
        static bool Near(double a, double b, double rel) => Math.Abs(a - b) <= Math.Max(Math.Abs(b) * rel, 1e-9);

        // HDR signal curve: known points of ST.2084
        Check("PQ curve", Near(HdrCurve.NitsToPq(100), 0.5081, 0.001) && Near(HdrCurve.NitsToPq(1000), 0.7518, 0.001) && Near(HdrCurve.PqToNits(0.7518), 1000, 0.005));

        var off = new HdrTune { Gamma = SdrGamma.Windows };
        Check("untouched tuning changes nothing", HdrCurve.Lut(off, 200, 800, true).Select((v, i) => Math.Abs(v - i / 4095.0)).Max() < 1e-6);
        var id = HdrCurve.Matrix(off);
        Check("untouched colours change nothing", id.Select((v, i) => Math.Abs(v - (i % 4 == 0 ? 1 : 0))).Max() < 1e-6);

        // SDR 8-bit value 64 at 200 nits white: gamma 2.2 gives 200 * (64/255)^2.2
        var g22 = new HdrTune { Gamma = SdrGamma.Gamma22 };
        double srgb = Math.Pow((64 / 255.0 + 0.055) / 1.055, 2.4) * 200;
        double fixedL = HdrCurve.Tone(srgb, g22, 200, 800, true);
        Check("SDR curve fix", Near(fixedL, 200 * Math.Pow(64 / 255.0, 2.2), 0.001), $"{srgb:0.00} -> {fixedL:0.00} nits");
        Check("SDR curve fix leaves highlights alone", Near(HdrCurve.Tone(600, g22, 200, 800, true), 600, 1e-6) && Near(HdrCurve.Tone(200, g22, 200, 800, true), 200, 1e-6));
        Check("SDR curve fix pauses in games", Near(HdrCurve.Tone(srgb, g22, 200, 800, false), srgb, 1e-6));

        // BT.1886 near-black protection and smooth sdrWhite boundary
        var bt = new HdrTune { Gamma = SdrGamma.Bt1886 };
        double btDark = HdrCurve.Tone(0.05, bt, 200, 800, true, 0.002);
        double g24Dark = HdrCurve.Tone(0.05, new HdrTune { Gamma = SdrGamma.Gamma24 }, 200, 800, true);
        Check("BT.1886 protects near-black and anchors ends", HdrCurve.Tone(0, bt, 200, 800, true) == 0 && Near(HdrCurve.Tone(200, bt, 200, 800, true), 200, 1e-6) && btDark > g24Dark,
            $"0.05 nits: BT.1886={btDark:0.0000}, G2.4={g24Dark:0.0000}");

        // Raised-black floor subtraction: zeroes <= bf, preserves midtones & highlights
        var bfTune = new HdrTune { Gamma = SdrGamma.Windows, BlackFloor = 32 }; // ~0.0512 nits
        double bfNits = HdrCurve.BlackFloorNits(32);
        Check("black floor fix", HdrCurve.Tone(bfNits * 0.9, bfTune, 200, 800, false) == 0 && HdrCurve.Tone(bfNits * 2, bfTune, 200, 800, false) > 0 && Near(HdrCurve.Tone(100, bfTune, 200, 800, false), 100, 0.005),
            $"bf={bfNits:0.000} nits");

        Check("highlight roll-off", Near(HdrCurve.RollOff(4000, 4000, 800), 800, 0.005) && Near(HdrCurve.RollOff(20, 4000, 800), 20, 0.01) && HdrCurve.RollOff(1500, 4000, 800) < 800,
            $"4000 -> {HdrCurve.RollOff(4000, 4000, 800):0}, 1000 -> {HdrCurve.RollOff(1000, 4000, 800):0}, 20 -> {HdrCurve.RollOff(20, 4000, 800):0.0} nits");

        // Soft-clip peak prevents Brightness boosts from clipping past PeakNits
        var brightBoost = new HdrTune { Gamma = SdrGamma.Windows, Brightness = 60, SoftClipPeak = true };
        double softPeak = HdrCurve.Tone(800, brightBoost, 200, 800, false);
        Check("soft-clip protects peak highlights", softPeak <= 801 && softPeak > 700, $"800 -> {softPeak:0} nits");

        // Every slider at both ends: the curve must keep rising, or gradients would break up
        string bad = "";
        foreach (var gm in new[] { SdrGamma.Windows, SdrGamma.Gamma22, SdrGamma.Bt1886 })
        foreach (int bf in new[] { 0, 50, 100 })
        foreach (int c in new[] { -100, 0, 100 }) foreach (int sh in new[] { -100, 0, 100 }) foreach (int h in new[] { -100, 0, 100 }) foreach (int b in new[] { -100, 0, 100 }) foreach (int r in new[] { 0, 4000 })
        {
            var t = new HdrTune { Gamma = gm, BlackFloor = bf, Contrast = c, Shadows = sh, Highlights = h, Brightness = b, RollOff = r, SoftClipPeak = true };
            double last = -1;
            for (int i = 0; i <= 256; i++)
            {
                double v = HdrCurve.Tone(HdrCurve.PqToNits(i / 256.0), t, 200, 800, true, 0.002);
                if (v < last - 1e-9 || double.IsNaN(v)) { bad = $"gamma {gm}, bf {bf}, contrast {c}, shadows {sh}, highlights {h}, brightness {b}, roll-off {r} at {i}"; break; }
                last = v;
            }
            if (bad.Length > 0) break;
        }
        Check("curve always rises with sliders at their limits", bad.Length == 0, bad);

        // White must stay neutral when saturation changes; Kelvin = 6500K at 0
        var sat = HdrCurve.Matrix(new HdrTune { Saturation = 100 });
        double[] w = [0.9504559, 1, 1.0890578];
        var wo = Enumerable.Range(0, 3).Select(r => sat[r * 3] * w[0] + sat[r * 3 + 1] * w[1] + sat[r * 3 + 2] * w[2]).ToArray();
        Check("saturation keeps white neutral", wo.Zip(w).All(p => Near(p.First, p.Second, 0.001)) && HdrCurve.KelvinFor(0) == 6500);

        // SDR sRGB clamp matrix: identity on sRGB, keeps D65 white neutral on DCI-P3, valid Windows ICC
        double[] srgbPrim = [0.640, 0.330, 0.300, 0.600, 0.150, 0.060, 0.3127, 0.3290];
        double[] p3Prim = [0.680, 0.320, 0.265, 0.690, 0.150, 0.060, 0.3127, 0.3290];
        var srgbId = HdrIcc.SrgbClampMatrix(srgbPrim);
        var p3Clamp = HdrIcc.SrgbClampMatrix(p3Prim);
        var p3White = Enumerable.Range(0, 3).Select(r => p3Clamp[r * 3] * w[0] + p3Clamp[r * 3 + 1] * w[1] + p3Clamp[r * 3 + 2] * w[2]).ToArray();
        var sdrBytes = HdrIcc.Write(HdrTuner.BuildSdrClamp(p3Prim), "SDR clamp test");
        Check("SDR sRGB clamp matrix & profile", srgbId.Select((v, i) => Math.Abs(v - (i % 4 == 0 ? 1 : 0))).Max() < 1e-4
            && p3White.Zip(w).All(p => Near(p.First, p.Second, 0.001)) && HdrTuner.IsValid(sdrBytes) && HdrIcc.GamutAreaRatio(p3Prim) > 1.25);

        // Profile file: write, read back (including lumi X=0,Y=Full,Z=0 and 4th MHC2 matrix offset column)
        var tune = new HdrTune { Saturation = 20, Contrast = 10, Temperature = 25, GreenGain = -10 };
        var data = HdrTuner.Build(tune, null, (0.001, 800, 250), 200, true, null);
        data.MatrixOffset = [0.001, -0.002, 0.003];
        var bytes = HdrIcc.Write(data, "test");
        var back = HdrIcc.Read(bytes);
        // Verify ICC lumi tag has X=0, Z=0 per ICC.1 spec
        int lumiIdx = bytes.AsSpan().IndexOf("lumi"u8);
        int lumiOff = lumiIdx > 0 ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(lumiIdx + 4)) : 0;
        bool lumiSpecOk = lumiOff > 0 && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(lumiOff + 8)) == 0
            && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(lumiOff + 16)) == 0;
        Check("profile file round trip & ICC lumi spec", back is { Luts: not null } && lumiSpecOk
            && Near(back.PeakNits, 800, 1e-4) && Near(back.FullFrameNits, 250, 1e-4) && back.ColorTags.Count == 5
            && back.Matrix.Zip(data.Matrix).All(p => Math.Abs(p.First - p.Second) < 1e-4)
            && back.MatrixOffset.Zip(data.MatrixOffset).All(p => Math.Abs(p.First - p.Second) < 1e-4)
            && back.Luts[1].Zip(data.Luts![1]).All(p => Math.Abs(p.First - p.Second) < 1e-4));
        Check("Windows accepts the profile file", HdrTuner.IsValid(bytes));

        // OLED text presets & DirectWrite offscreen renderer
        var ot = new OledTextSettings();
        ot.ApplyPreset(OledPanelPreset.QdOled);
        var vals = OledText.ValuesFor(ot);
        var rendered = Native.DirectWrite.RenderPixels(120, 40, 96, true, 1.9f, 1.0f, 1.8f, 0f, 0, [new("Segoe UI", 12, 400, "OLED", 8)]);
        Check("OLED text preset & DirectWrite render", vals["PixelStructure"] == 0 && vals["ClearTypeLevel"] == 0 && vals["GammaLevel"] == 1900 && vals["GrayscaleEnhancedContrastLevel"] == 180
            && rendered is { Length: 120 * 40 * 4 } && rendered.Any(b => b > 30));

        // Variable refresh
        Check("frame doubling threshold (NVIDIA default, 240 Hz)", Math.Abs(LfcMath.DoublesBelow(240, 48, NvTweaks.SplitDefault) - 58.4) < 0.5, $"{LfcMath.DoublesBelow(240, 48, NvTweaks.SplitDefault):0.0} FPS");
        Check("frame doubling threshold (as late as possible)", Math.Abs(LfcMath.DoublesBelow(240, 48, NvTweaks.SplitLowest) - 48) < 0.5);
        Check("admin step takes listed values only", NvTweaks.Parse("vrrMonAdj=75;VRRAlwaysOn=default") is { Count: 2 } && NvTweaks.Parse("vrrMonAdj=9999") == null
            && NvTweaks.Parse("ImagePath=1") == null && NvTweaks.Parse("vrrMonAdj") == null);
        Check("frame cap", NvDriverSettings.CapFor(144) == 138 && NvDriverSettings.CapFor(240) == 224 && NvDriverSettings.CapFor(120) == 116);
        Check("every driver value offers its default", NvTweaks.All.All(t => t.Choices.Any(c => c.Value == t.Default)));
        // What has to be put back later must survive a restart
        var set = new AppSettings
        {
            HdrTunes = [new() { DevicePath = "x", Enabled = true, Gamma = SdrGamma.Gamma24, PeakNits = 812.5, BaseProfile = "old.icc", InstalledProfile = "new.icc" }],
            VrrScreens = [new() { DevicePath = "x", MinHz = 60, NoDoubling = true }],
            NvTweaksBefore = new() { ["a"] = null, ["b"] = 0x80000055 },
            OledText = new() { Enabled = true, SmoothingBefore = 2, DisplaysBefore = new() { ["DISPLAY1"] = new() { ["PixelStructure"] = null, ["ClearTypeLevel"] = 70 } } },
        };
        var json = System.Text.Json.JsonSerializer.Serialize(set, SettingsJson.Default.AppSettings);
        var again = System.Text.Json.JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings)!;
        Check("settings survive a restart", System.Text.Json.JsonSerializer.Serialize(again, SettingsJson.Default.AppSettings) == json
            && again.HdrTunes[0] is { Gamma: SdrGamma.Gamma24, BaseProfile: "old.icc", PeakNits: 812.5 } && again.VrrScreens[0].MinHz == 60
            && again.NvTweaksBefore["a"] == null && again.NvTweaksBefore["b"] == 0x80000055
            && again.OledText.DisplaysBefore["DISPLAY1"]["PixelStructure"] == null && again.OledText.DisplaysBefore["DISPLAY1"]["ClearTypeLevel"] == 70);
        Check("Windows graphics settings text", WindowsGraphics.With("AutoHDREnable=0;VRROptimizeEnable=1;", "AutoHDREnable", true) == "VRROptimizeEnable=1;AutoHDREnable=1;");
        return fails;
    }

    /// <summary>Runs the DirectX part of the measuring window on a window that's never shown.</summary>
    static string TestPicture()
    {
        var h = Native.Win32.CreateWindowExW(0, "STATIC", "", 0x80000000 /*WS_POPUP, not visible*/, 0, 0, 64, 64, 0, 0, 0, 0);
        try
        {
            using var s = new Native.Dxgi.HdrSurface(h, 64, 64);
            for (int i = 0; i < 3; i++) s.Draw([(0, 0, 64, 64, 10000, 10000, 10000), (16, 16, 32, 32, 600, 600, 600)]);
            return "works";
        }
        catch (Exception ex) { return "FAILED: " + ex.Message; }
        finally { Native.Win32.DestroyWindow(h); }
    }

    /// <summary>What this PC reports (read only).</summary>
    public static void Live(StringBuilder sb)
    {
        try
        {
            foreach (var t in HdrTuner.Targets())
            {
                var edid = Edid.Read(t.DevicePath);
                sb.AppendLine($"  HDR {t.Name}: supported={t.Supported} on={t.On}, SDR white {HdrTuner.SdrWhite(t):0} nits, profile {HdrTuner.ActiveProfile(t) ?? "none"}");
                if (HdrTuner.LoadProfile(HdrTuner.ActiveProfile(t)) is { } p) sb.AppendLine($"    profile limits: min {p.MinNits:0.####}, peak {p.PeakNits:0}, full screen {p.FullFrameNits:0} nits, LUT={p.Luts != null}");
                if (Native.Dxgi.OutputLimits(t.Gdi) is { } l) sb.AppendLine($"    games see: min {l.Min:0.####}, peak {l.Peak:0}, full screen {l.Full:0} nits, HDR={l.Hdr}");
                sb.AppendLine($"    monitor says: {Edid.Describe(edid)}, lowest refresh {Edid.MinRefresh(edid)} Hz, primaries {(Edid.Primaries(edid) is { } pr ? string.Join(" ", pr.Select(x => x.ToString("0.000"))) : "?")}");
                var v = NvVrr.Read(t.Gdi);
                var o = NvVrr.ReadOverride(t.Gdi, out int st);
                sb.AppendLine($"    VRR: {v?.ToString() ?? "no NVIDIA info"}; override {(o is { } x2 ? $"off={x2.VrrOff} noDoubling={x2.NoDoubling} maxFrame={x2.MaxFrameUs} us" : $"none ({Native.NvApi.Error(st)})")}");
            }
            sb.AppendLine($"  HDR test picture (hidden window): {TestPicture()}");
            var ids = new[] { NvDriverSettings.GsyncFeature, NvDriverSettings.GsyncRequest, NvDriverSettings.GsyncAppMode, NvDriverSettings.VSync, NvDriverSettings.MaxFps };
            var now = NvDriverSettings.Read(ids);
            sb.AppendLine("  NVIDIA global: " + string.Join(", ", ids.Select(i => $"0x{i:X8}={(now.TryGetValue(i, out uint u) ? $"0x{u:X}" : "not set")}")));
            if (now.Count > 0) sb.AppendLine($"  NVIDIA accepts its own values back (not saved): {NvDriverSettings.Write(now.ToDictionary(k => k.Key, k => (uint?)k.Value), save: false) ?? "yes"}");
            sb.AppendLine($"  NVIDIA cards: {string.Join("; ", NvTweaks.Adapters().Select(a => a.Key))}");
            sb.AppendLine($"  hidden values set: [{string.Join(", ", NvTweaks.Read().Select(k => $"{k.Key}={k.Value}"))}], known to this driver: {NvTweaks.KnownToDriver().Count} of {NvTweaks.All.Length}");
            sb.AppendLine($"  Windows: variable refresh={WindowsGraphics.VariableRefresh}, Auto HDR={WindowsGraphics.AutoHdr}, windowed optimizations={WindowsGraphics.WindowedOptimizations}; font smoothing type {OledText.SmoothingType}");
            foreach (var st in OledText.LiveStatus())
                sb.AppendLine($"  DirectWrite {st.Name} ({Math.Round(st.Scale * 100)}%): {st.Params?.Summary ?? "unavailable"}");
        }
        catch (Exception ex) { sb.AppendLine("  picture info error: " + ex); }
    }
}
