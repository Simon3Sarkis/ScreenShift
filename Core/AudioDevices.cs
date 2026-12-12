using System.Runtime.InteropServices;

namespace ScreenShift.Core;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Sound outputs and switching the default one (e.g. TV speakers with the TV profile, headset at the desk).
/// Listing uses the documented Core Audio API; setting the default uses IPolicyConfig, the interface the Sound
/// settings page itself uses (not documented, but stable since Windows 7 and used by every audio switcher).
/// </summary>
public static class AudioDevices
{
    public static List<AudioDevice> Outputs()
    {
        var list = new List<AudioDevice>();
        IMMDeviceEnumerator? en = null;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            string? def = null;
            if (en.GetDefaultAudioEndpoint(0, 1, out var d) == 0 && d != null) { d.GetId(out def); Marshal.ReleaseComObject(d); }
            if (en.EnumAudioEndpoints(0 /*render*/, 1 /*ACTIVE*/, out var col) != 0 || col == null) return list;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0 || dev == null) continue;
                try
                {
                    dev.GetId(out var id);
                    list.Add(new AudioDevice(id, FriendlyName(dev) ?? id, id == def));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(col);
        }
        catch (Exception ex) { Log.Write("Audio list failed: " + ex.Message); }
        finally { if (en != null) Marshal.ReleaseComObject(en); }
        return list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Makes the device the default for everything (console, multimedia and communications).</summary>
    public static bool SetDefault(string id)
    {
        object? pc = null;
        try
        {
            pc = new PolicyConfigClient();
            var cfg = (IPolicyConfig)pc;
            bool ok = true;
            for (int role = 0; role < 3; role++) ok &= cfg.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }
        catch (Exception ex) { Log.Write("Audio switch failed: " + ex.Message); return false; }
        finally { if (pc != null) Marshal.ReleaseComObject(pc); }
    }

    static string? FriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0 /*STGM_READ*/, out var store) != 0 || store == null) return null;
        try
        {
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };   // PKEY_Device_FriendlyName
            var pv = new PROPVARIANT();
            if (store.GetValue(ref key, ref pv) != 0) return null;
            try { return pv.vt == 31 /*VT_LPWSTR*/ ? Marshal.PtrToStringUni(pv.p) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public nint p; public nint p2; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
    }

    /// <summary>IPolicyConfig (Windows 7+). Only SetDefaultEndpoint is used; earlier slots keep the vtable order.</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, nint fmt);
        [PreserveSig] int GetDeviceFormat(string id, int def, nint fmt);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, nint fmt, nint mix);
        [PreserveSig] int GetProcessingPeriod(string id, int def, nint p1, nint p2);
        [PreserveSig] int SetProcessingPeriod(string id, nint p);
        [PreserveSig] int GetShareMode(string id, nint mode);
        [PreserveSig] int SetShareMode(string id, nint mode);
        [PreserveSig] int GetPropertyValue(string id, nint key, nint pv);
        [PreserveSig] int SetPropertyValue(string id, nint key, nint pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, int visible);
    }
}
