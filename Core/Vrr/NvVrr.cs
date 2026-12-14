using System.Runtime.InteropServices;
using ScreenShift.Native;

namespace ScreenShift.Core.Vrr;

/// <summary>What the NVIDIA driver says about variable refresh on one screen.</summary>
public sealed record VrrInfo(bool Possible, bool Enabled, bool Requested, bool Active, bool Indicator);

/// <summary>
/// Variable refresh per screen on NVIDIA: NvAPI_Disp_GetVRRInfo for the state, NvAPI_DISP_SetAdaptiveSyncData to turn it off,
/// to stop frame doubling or to change the lowest refresh rate. These are live driver overrides, not stored settings,
/// so <see cref="ApplyAll"/> runs at start and after every display change.
/// </summary>
public static unsafe class NvVrr
{
    const uint IdGetVrrInfo = 0xDF8FDA57, IdGetAdaptiveSync = 0xB73D1EE9, IdSetAdaptiveSync = 0x3EEBBA1D;

    [StructLayout(LayoutKind.Sequential)]
    struct VrrInfoV1 { public uint version, flags; fixed uint reserved[4]; }

    [StructLayout(LayoutKind.Sequential)]
    struct GetSyncV1 { public uint version, maxFrameIntervalUs, flags, lastFlipRefreshCount; public ulong lastFlipTime; public uint flipToken; fixed uint reserved[3]; }

    [StructLayout(LayoutKind.Sequential)]
    struct SetSyncV2 { public uint version, maxFrameIntervalUs, flags, reserved1; public ulong maxFrameIntervalNs; fixed uint reserved[4]; }

    public static VrrInfo? Read(string gdi)
    {
        var fn = (delegate* unmanaged[Cdecl]<uint, VrrInfoV1*, int>)NvApi.Get(IdGetVrrInfo);
        if (fn == null || NvApi.DisplayId(gdi) is not uint id) return null;
        var i = new VrrInfoV1 { version = NvApi.Version(sizeof(VrrInfoV1), 1) };
        int r = fn(id, &i);
        if (r != 0) { Log.Write($"VRR info failed on {gdi}: {NvApi.Error(r)}"); return null; }
        return new VrrInfo((i.flags & 2) != 0, (i.flags & 1) != 0, (i.flags & 4) != 0, (i.flags & 16) != 0, (i.flags & 8) != 0);
    }

    /// <summary>The per-screen override in force now. Null when the driver has nothing to report (see <paramref name="status"/>).</summary>
    public static (bool VrrOff, bool NoDoubling, uint MaxFrameUs)? ReadOverride(string gdi, out int status)
    {
        status = -1;
        var fn = (delegate* unmanaged[Cdecl]<uint, GetSyncV1*, int>)NvApi.Get(IdGetAdaptiveSync);
        if (fn == null || NvApi.DisplayId(gdi) is not uint id) return null;
        var d = new GetSyncV1 { version = NvApi.Version(sizeof(GetSyncV1), 1) };
        status = fn(id, &d);
        return status == 0 ? ((d.flags & 1) != 0, (d.flags & 2) != 0, d.maxFrameIntervalUs) : null;
    }

    /// <summary>Returns null on success, else what went wrong.</summary>
    public static string? Write(string gdi, VrrScreen s)
    {
        var fn = (delegate* unmanaged[Cdecl]<uint, SetSyncV2*, int>)NvApi.Get(IdSetAdaptiveSync);
        if (fn == null) return "This NVIDIA driver can't change it per screen.";
        if (NvApi.DisplayId(gdi) is not uint id) return "This screen isn't on an NVIDIA card.";
        var d = new SetSyncV2
        {
            version = NvApi.Version(sizeof(SetSyncV2), 2),
            flags = (s.VrrOff ? 1u : 0) | (s.NoDoubling ? 2u : 0),
            maxFrameIntervalNs = s.MinHz > 0 ? (ulong)(1_000_000_000L / s.MinHz) : 0,   // 0 = the monitor's own value
        };
        int r = fn(id, &d);
        Log.Write($"VRR on {s.Name}: {(s.VrrOff ? "off" : "on")}, doubling {(s.NoDoubling ? "off" : "on")}, min {(s.MinHz > 0 ? s.MinHz + " Hz" : "default")} -> {(r == 0 ? "ok" : NvApi.Error(r))}");
        return r == 0 ? null : NvApi.Error(r);
    }

    /// <summary>Re-applies the saved per-screen choices. Screens left at the default are not touched.</summary>
    public static void ApplyAll(IEnumerable<VrrScreen> saved)
    {
        var want = saved.Where(s => !s.IsDefault).ToList();
        if (want.Count == 0 || !NvApi.Available) return;
        foreach (var (gdi, id) in Monitors.Identify())
            if (want.FirstOrDefault(s => s.DevicePath.Equals(id.DevicePath, StringComparison.OrdinalIgnoreCase)) is { } s) Write(gdi, s);
    }
}
