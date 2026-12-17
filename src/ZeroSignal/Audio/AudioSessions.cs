using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZeroSignal.Audio;

public sealed record AudioSessionInfo(int ProcessId, string ProcessName, int State, float Peak, string Device);

/// <summary>
/// Read-only view of the Windows audio sessions on the active output devices: which process
/// owns each one, whether it is active, and its current peak level as reported by the audio
/// engine's own meter. This inspects levels only; it does not capture audio.
/// </summary>
public static class AudioSessions
{
    public static List<AudioSessionInfo> Snapshot()
    {
        var result = new List<AudioSessionInfo>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* ACTIVE */, out var devices) < 0) return result;
            devices.GetCount(out int deviceCount);
            for (int d = 0; d < deviceCount; d++)
            {
                if (devices.Item(d, out var device) < 0) continue;
                try
                {
                    device.GetId(out string deviceId);
                    var iid = typeof(IAudioSessionManager2).GUID;
                    if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object mgrObj) < 0) continue;
                    var mgr = (IAudioSessionManager2)mgrObj;
                    if (mgr.GetSessionEnumerator(out var sessions) < 0) continue;
                    sessions.GetCount(out int count);
                    for (int i = 0; i < count; i++)
                    {
                        if (sessions.GetSession(i, out var ctl) < 0) continue;
                        try
                        {
                            var ctl2 = (IAudioSessionControl2)ctl;
                            ctl2.GetState(out int state);
                            ctl2.GetProcessId(out uint pid);
                            float peak = 0;
                            if (ctl is IAudioMeterInformation meter) meter.GetPeakValue(out peak);
                            string name = "?";
                            try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
                            result.Add(new AudioSessionInfo((int)pid, name, state, peak, deviceId.Length > 12 ? deviceId[^12..] : deviceId));
                        }
                        catch { }
                        finally { Marshal.ReleaseComObject(ctl); }
                    }
                    Marshal.ReleaseComObject(sessions);
                    Marshal.ReleaseComObject(mgr);
                }
                finally { Marshal.ReleaseComObject(device); }
            }
            Marshal.ReleaseComObject(devices);
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return result;
    }

    /// <summary>Peak level (0..1) the audio engine reports for a process's sessions, or -1 if it has none.</summary>
    public static float PeakFor(IEnumerable<int> processIds)
    {
        var set = processIds.ToHashSet();
        float peak = -1;
        foreach (var s in Snapshot())
            if (set.Contains(s.ProcessId)) peak = Math.Max(peak, s.Peak);
        return peak;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(IntPtr param, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
