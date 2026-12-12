using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenMusic.App.Interop;

/// <summary>
/// The programs playing sound on this PC and how loud each is right now (Core Audio's sessions and their peak meters).
/// Only the loudness is read, never the sound, and nothing is changed. Used from thread-pool threads; not from two at once.
/// </summary>
internal sealed class AudioSessions : IDisposable
{
    private sealed record Session(string Process, IAudioSessionControl2 Control, IAudioMeterInformation Meter);

    private readonly List<Session> _sessions = [];
    private readonly Dictionary<uint, string?> _names = [];

    public int Count => _sessions.Count;

    /// <summary>Looks for the sessions of the programs <paramref name="wanted"/> says yes to, on every output.</summary>
    public void Refresh(Func<string, bool> wanted)
    {
        Release();
        var seen = new HashSet<uint>();
        Each((control, pid) =>
        {
            seen.Add(pid);
            if (NameOf(pid) is not { } name || !wanted(name)) return false;
            _sessions.Add(new Session(name, control, (IAudioMeterInformation)control));
            return true;
        });
        // A process id can come back as another program.
        foreach (var gone in _names.Keys.Where(p => !seen.Contains(p)).ToList()) _names.Remove(gone);
    }

    /// <summary>The loudest found session's peak (0…1), and whether any of them is open for sound at all.</summary>
    public (double Peak, bool AnyActive) Read()
    {
        var peak = 0.0;
        var active = false;
        foreach (var s in _sessions)
        {
            if (s.Control.GetState(out var state) != 0 || state != AudioSessionStateActive) continue;
            active = true;
            if (s.Meter.GetPeakValue(out var value) == 0) peak = Math.Max(peak, value);
        }
        return (peak, active);
    }

    /// <summary>Every program with a sound session (its process name), to choose from.</summary>
    public static IReadOnlyList<string> Programs()
    {
        using var all = new AudioSessions();
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        all.Each((_, pid) =>
        {
            if (all.NameOf(pid) is { } name) names.Add(name);
            return false;
        });
        return [.. names];
    }

    private void Each(Func<IAudioSessionControl2, uint, bool> keep)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDeviceCollection? devices = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(0, 1, out devices) != 0 || devices is null || devices.GetCount(out var count) != 0) return;
            for (uint d = 0; d < count; d++)
            {
                IMMDevice? device = null;
                object? manager = null;
                IAudioSessionEnumerator? list = null;
                try
                {
                    var id = typeof(IAudioSessionManager2).GUID;
                    if (devices.Item(d, out device) != 0 || device is null || device.Activate(ref id, 0x17, IntPtr.Zero, out manager) != 0
                        || manager is not IAudioSessionManager2 sessions || sessions.GetSessionEnumerator(out list) != 0 || list is null
                        || list.GetCount(out var n) != 0) continue;
                    for (var i = 0; i < n; i++)
                    {
                        if (list.GetSession(i, out var control) != 0 || control is null) continue;
                        var kept = false;
                        try
                        {
                            // Windows' own sounds, and Songless itself, are never speech.
                            if (control is IAudioSessionControl2 session && session.IsSystemSoundsSession() != 0
                                && session.GetProcessId(out var pid) >= 0 && pid != 0 && pid != (uint)Environment.ProcessId)
                                kept = keep(session, pid);
                        }
                        finally
                        {
                            if (!kept) Marshal.ReleaseComObject(control);
                        }
                    }
                }
                catch (COMException) { } // a device unplugged meanwhile
                finally
                {
                    Free(list);
                    Free(manager);
                    Free(device);
                }
            }
        }
        finally
        {
            Free(devices);
            Free(enumerator);
        }
    }

    private string? NameOf(uint pid)
    {
        if (_names.TryGetValue(pid, out var known)) return known;
        string? name = null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return _names[pid] = name;
    }

    private static void Free(object? com)
    {
        if (com is not null) Marshal.ReleaseComObject(com);
    }

    private void Release()
    {
        foreach (var s in _sessions) Marshal.ReleaseComObject(s.Control);
        _sessions.Clear();
    }

    public void Dispose() => Release();

    private const int AudioSessionStateActive = 1;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection? devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    /// <summary>IAudioSessionControl's methods first, then IAudioSessionControl2's.</summary>
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(IntPtr group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        /// <summary>0 (S_OK): it is; 1 (S_FALSE): it isn't.</summary>
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
