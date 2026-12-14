using ScreenShift.Native;

namespace ScreenShift.Core.Vrr;

public enum GsyncMode { Off = 0, Fullscreen = 1, FullscreenAndWindowed = 2 }

/// <summary>
/// The "Manage 3D settings > Global" values of the NVIDIA Control Panel that matter for variable refresh, through NVAPI's
/// driver settings (DRS). Setting IDs are from the public NvApiDriverSettings.h.
/// </summary>
public static unsafe class NvDriverSettings
{
    public const uint GsyncFeature = 0x1094F157, GsyncRequest = 0x1094F1F7, GsyncAppMode = 0x1194F158;
    public const uint VSync = 0x00A879CF, MaxFps = 0x10835002;
    public const uint VSyncApp = 0x60925292, VSyncOff = 0x08416747, VSyncOn = 0x47814940;

    const uint IdCreate = 0x0694D52E, IdDestroy = 0xDAD9CFF8, IdLoad = 0x375DBD6B, IdSave = 0xFCBC7E14,
               IdBase = 0xDA8466A0, IdGet = 0x73BF8338, IdSet = 0x577DD202, IdDelete = 0xE4A26362;
    const int NotFound = -160;

    // NVDRS_SETTING_V1, packed to 4 bytes: version, name[2048 wchar], id, type, location, 2 flags, predefined[4100], current[4100]
    const int SettingSize = 12320, OffId = 4100, OffCurrent = 8220;

    /// <summary>Opens the driver's settings, runs <paramref name="body"/> on the global profile and closes them again. Null when the driver doesn't answer.</summary>
    static T? WithGlobalProfile<T>(Func<nint, nint, T> body) where T : class
    {
        var create = (delegate* unmanaged[Cdecl]<nint*, int>)NvApi.Get(IdCreate);
        var destroy = (delegate* unmanaged[Cdecl]<nint, int>)NvApi.Get(IdDestroy);
        var load = (delegate* unmanaged[Cdecl]<nint, int>)NvApi.Get(IdLoad);
        var getBase = (delegate* unmanaged[Cdecl]<nint, nint*, int>)NvApi.Get(IdBase);
        if (create == null || destroy == null || load == null || getBase == null) return null;
        nint session, profile;
        if (create(&session) != 0) return null;
        try { return load(session) == 0 && getBase(session, &profile) == 0 ? body(session, profile) : null; }
        finally { destroy(session); }
    }

    /// <summary>Current global values. A value the driver doesn't report is missing from the result.</summary>
    public static Dictionary<uint, uint> Read(params uint[] ids) => WithGlobalProfile((s, p) =>
    {
        var d = new Dictionary<uint, uint>();
        var get = (delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, int>)NvApi.Get(IdGet);
        if (get == null) return d;
        foreach (var id in ids)
        {
            var buf = new byte[SettingSize];
            fixed (byte* b = buf)
            {
                *(uint*)b = NvApi.Version(SettingSize, 1);
                if (get(s, p, id, b) == 0) d[id] = *(uint*)(b + OffCurrent);
            }
        }
        return d;
    }) ?? [];

    /// <summary>Writes global values (null = back to the driver's default). Returns null on success, else what went wrong. With <paramref name="save"/> false it only checks that the driver accepts them.</summary>
    public static string? Write(IReadOnlyDictionary<uint, uint?> values, bool save = true)
    {
        var msg = WithGlobalProfile((s, p) =>
        {
            var set = (delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)NvApi.Get(IdSet);
            var store = (delegate* unmanaged[Cdecl]<nint, int>)NvApi.Get(IdSave);
            var delete = (delegate* unmanaged[Cdecl]<nint, nint, uint, int>)NvApi.Get(IdDelete);
            if (set == null || store == null || delete == null) return "This NVIDIA driver doesn't offer its settings.";
            foreach (var (id, value) in values)
            {
                if (value is not uint v)
                {
                    int dr = delete(s, p, id);
                    if (dr != 0 && dr != NotFound) return $"The driver refused a setting: {NvApi.Error(dr)}";
                    continue;
                }
                var buf = new byte[SettingSize];
                fixed (byte* b = buf)
                {
                    *(uint*)b = NvApi.Version(SettingSize, 1);
                    *(uint*)(b + OffId) = id;      // type 0 = DWORD
                    *(uint*)(b + OffCurrent) = v;
                    int r = set(s, p, b);
                    if (r != 0) return $"The driver refused a setting: {NvApi.Error(r)}";
                }
            }
            if (!save) return "";
            int sr = store(s);
            Log.Write($"NVIDIA global settings {string.Join(", ", values.Select(v => $"0x{v.Key:X8}={v.Value?.ToString() ?? "default"}"))} -> {(sr == 0 ? "ok" : NvApi.Error(sr))}");
            return sr == 0 ? "" : NvApi.Error(sr);
        });
        return msg switch { null => "The NVIDIA driver didn't answer.", "" => null, _ => msg };
    }

    /// <summary>The three values behind "Enable G-SYNC" in the NVIDIA Control Panel. Null = the driver's default.</summary>
    public static Dictionary<uint, uint?> ForGsync(GsyncMode? m) => new()
    {
        [GsyncFeature] = m == null ? null : m == GsyncMode.Off ? 0u : 1u, [GsyncRequest] = (uint?)m, [GsyncAppMode] = (uint?)m,
    };

    /// <summary>The frame cap that keeps a game just inside the variable range: the faster the screen, the more room it needs.</summary>
    public static int CapFor(double maxHz) => (int)Math.Floor(maxHz - maxHz * maxHz / 3600);
}
