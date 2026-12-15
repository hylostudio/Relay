using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Relay.Desktop.Services.Audio;

public interface IVolumeChannel
{
    string Name { get; }
    float Volume { get; set; }
    bool Muted { get; set; }
}

/// <summary>One app in the mixer (all of its audio sessions together).</summary>
public sealed class AppVolume : IVolumeChannel
{
    internal readonly List<ISimpleAudioVolume> Volumes = new();
    internal readonly List<IAudioMeterInformation> Meters = new();

    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public string? ExePath { get; set; }
    public bool IsSystemSounds { get; init; }
    public int ProcessId { get; init; }

    public float Volume
    {
        get { try { Volumes[0].GetMasterVolume(out float v); return v; } catch (Exception) { return 0; } }
        set
        {
            var ctx = Guid.Empty;
            foreach (var v in Volumes) try { v.SetMasterVolume(Math.Clamp(value, 0f, 1f), ref ctx); } catch (Exception) { }
        }
    }

    public bool Muted
    {
        get { try { Volumes[0].GetMute(out bool m); return m; } catch (Exception) { return false; } }
        set
        {
            var ctx = Guid.Empty;
            foreach (var v in Volumes) try { v.SetMute(value, ref ctx); } catch (Exception) { }
        }
    }

    public float Peak
    {
        get
        {
            float max = 0;
            foreach (var m in Meters) try { m.GetPeakValue(out float p); max = Math.Max(max, p); } catch (Exception) { }
            return max;
        }
    }
}

/// <summary>The default playback device: its name, master volume and mute.</summary>
public sealed class OutputDevice : IVolumeChannel
{
    internal IAudioEndpointVolume? Endpoint;
    internal IAudioMeterInformation? Meter;

    public string Name { get; init; } = "Speakers";

    public float Volume
    {
        get { try { Endpoint!.GetMasterVolumeLevelScalar(out float v); return v; } catch (Exception) { return 0; } }
        set { var ctx = CoreAudio.OwnContext; try { Endpoint?.SetMasterVolumeLevelScalar(Math.Clamp(value, 0f, 1f), ref ctx); } catch (Exception) { } }
    }

    public bool Muted
    {
        get { try { Endpoint!.GetMute(out bool m); return m; } catch (Exception) { return false; } }
        set { var ctx = CoreAudio.OwnContext; try { Endpoint?.SetMute(value, ref ctx); } catch (Exception) { } }
    }

    public float Peak { get { try { Meter!.GetPeakValue(out float p); return p; } catch (Exception) { return 0; } } }
}

/// <summary>One Windows audio endpoint (speakers, headphones, a microphone), with what Windows reports about it.</summary>
public sealed record AudioEndpointInfo(
    string Name, string Adapter, string Description, bool IsCapture, string State, bool IsDefault,
    string InstanceId, int Vid, int Pid, int SampleRate, int Channels, int BitsPerSample)
{
    public string Format => SampleRate > 0 ? $"{SampleRate / 1000.0:0.#} kHz · {ChannelText} · {BitsPerSample}-bit (Windows shared-mode format)" : "Not reported";
    private string ChannelText => Channels switch { 1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", > 0 => $"{Channels} channels", _ => "? channels" };
}

public static class CoreAudio
{
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    private const int CLSCTX_ALL = 23;

    /// <summary>Event context of volume changes Relay makes itself (so they do not pop up the volume flyout).</summary>
    public static readonly Guid OwnContext = new("6f0b5e4c-2a51-4f42-9d6b-50455249a0d1");

    /// <summary>Watches the default output's volume and mute, also across device switches (headset to speakers).</summary>
    public sealed class Watcher : IDisposable, IMMNotificationClient, IAudioEndpointVolumeCallback
    {
        private IMMDeviceEnumerator? _enumerator;
        private IAudioEndpointVolume? _endpoint;
        private readonly object _gate = new();

        /// <summary>Raised on a COM thread: volume 0..1, muted, and whether the change came from outside Relay.</summary>
        public event Action<float, bool, bool>? VolumeChanged;
        /// <summary>Raised on a COM thread when the default output device changed: call <see cref="Reattach"/> from the owner's thread.</summary>
        public event Action? DeviceChanged;

        public void Start()
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            Attach();
        }

        /// <summary>Follows the new default output; call on the thread that called <see cref="Start"/>.</summary>
        public void Reattach() => Attach();

        private void Attach()
        {
            lock (_gate)
            {
                if (_endpoint != null) { try { _endpoint.UnregisterControlChangeNotify(this); } catch (Exception) { } }
                _endpoint = null;
                if (_enumerator == null) return;
                var device = Resolve(_enumerator, false);
                if (device == null) return;
                var iid = IID_IAudioEndpointVolume;
                if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object ev) != 0) return;
                _endpoint = (IAudioEndpointVolume)ev;
                _endpoint.RegisterControlChangeNotify(this);
            }
        }

        int IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
        {
            try
            {
                // AUDIO_VOLUME_NOTIFICATION_DATA: GUID guidEventContext, BOOL bMuted, float fMasterVolume, ...
                var context = Marshal.PtrToStructure<Guid>(data);
                bool muted = Marshal.ReadInt32(data, 16) != 0;
                float volume = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
                VolumeChanged?.Invoke(volume, muted, context != OwnContext);
            }
            catch (Exception) { }
            return 0;
        }

        int IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id)
        {
            if (flow == EDataFlow.Render && role == ERole.Multimedia)
            {
                // The owner re-attaches on its own thread (Core Audio forbids waiting on this one).
                DeviceChanged?.Invoke();
            }
            return 0;
        }

        int IMMNotificationClient.OnDeviceStateChanged(string? id, int state)
        {
            DeviceChanged?.Invoke();
            return 0;
        }
        int IMMNotificationClient.OnDeviceAdded(string? id) => 0;
        int IMMNotificationClient.OnDeviceRemoved(string? id) => 0;
        int IMMNotificationClient.OnPropertyValueChanged(string? id, PROPERTYKEY key) => 0;

        public void Dispose()
        {
            lock (_gate)
            {
                try { _endpoint?.UnregisterControlChangeNotify(this); } catch (Exception) { }
                try { _enumerator?.UnregisterEndpointNotificationCallback(this); } catch (Exception) { }
                _endpoint = null;
                _enumerator = null;
            }
        }
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string? id, PROPERTYKEY key);
    }

    public static List<(string Id, string Name)> Choices(bool microphone)
    {
        var devices = new List<(string Id, string Name)>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        var flow = microphone ? EDataFlow.Capture : EDataFlow.Render;
        if (enumerator.EnumAudioEndpoints(flow, 1, out var ptr) != 0 || ptr == IntPtr.Zero) return devices;
        var collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(ptr);
        Marshal.Release(ptr);
        collection.GetCount(out int count);
        for (int i = 0; i < count; i++)
            if (collection.Item(i, out var device) == 0 && device.GetId(out string id) == 0)
                devices.Add((id, FriendlyName(device) ?? Loc.T("Device")));
        return devices;
    }

    private static IMMDevice? Resolve(IMMDeviceEnumerator enumerator, bool microphone)
    {
        var settings = AppState.Current.Settings;
        string id = microphone ? settings.MicrophoneId : settings.OutputId;
        if (!string.IsNullOrEmpty(id))
        {
            // Never mute a different device when the selected headset is unplugged.
            if (enumerator.GetDevice(id, out var selected) != 0 || selected.GetState(out int state) != 0 || state != 1)
                return null;
            return selected;
        }
        var flow = microphone ? EDataFlow.Capture : EDataFlow.Render;
        return enumerator.GetDefaultAudioEndpoint(flow, ERole.Multimedia, out var device) == 0 ? device : null;
    }

    public static OutputDevice? Endpoint(bool microphone)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        var device = Resolve(enumerator, microphone);
        return device == null ? null : OpenEndpoint(device);
    }

    private static OutputDevice? OpenEndpoint(IMMDevice device)
    {
        var output = new OutputDevice { Name = FriendlyName(device) ?? "Speakers" };
        var iid = IID_IAudioEndpointVolume;
        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object ev) == 0) output.Endpoint = (IAudioEndpointVolume)ev;
        iid = IID_IAudioMeterInformation;
        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object em) == 0) output.Meter = (IAudioMeterInformation)em;

        return output.Endpoint == null ? null : output;
    }

    public static (OutputDevice? Device, List<AppVolume> Apps) Read()
    {
        var apps = new List<AppVolume>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        var selected = Resolve(enumerator, false);
        var output = selected == null ? null : OpenEndpoint(selected);
        var byKey = new Dictionary<string, AppVolume>(StringComparer.OrdinalIgnoreCase);
        if (enumerator.EnumAudioEndpoints(EDataFlow.Render, 1, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            var endpoints = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(ptr);
            Marshal.Release(ptr);
            endpoints.GetCount(out int count);
            for (int i = 0; i < count; ++i)
                if (endpoints.Item(i, out var device) == 0) CollectApps(device, byKey);
        }
        apps.AddRange(byKey.Values.Where(a => a.Volumes.Count != 0)
            .OrderBy(a => a.IsSystemSounds).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase));
        return (output, apps);
    }

    private static void CollectApps(IMMDevice device, Dictionary<string, AppVolume> byKey)
    {
        var iid = IID_IAudioSessionManager2;
        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object sm) != 0) return;
        var manager = (IAudioSessionManager2)sm;
        if (manager.GetSessionEnumerator(out IAudioSessionEnumerator sessions) != 0) return;
        sessions.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            if (sessions.GetSession(i, out IAudioSessionControl control) != 0 || control is not IAudioSessionControl2 c2) continue;
            control.GetState(out int state);
            if (state == 2) continue;  // AudioSessionStateExpired
            c2.GetProcessId(out uint pid);
            bool system = c2.IsSystemSoundsSession() == 0;
            string? exe = system ? null : ExePath((int)pid);
            if (!system && pid != 0 && exe == null && !ProcessExists((int)pid)) continue;  // process gone
            string key = system ? "system" : exe ?? $"pid:{pid}";
            if (!byKey.TryGetValue(key, out var app))
            {
                control.GetDisplayName(out string display);
                app = new AppVolume
                {
                    Key = key, IsSystemSounds = system, ProcessId = (int)pid, ExePath = exe,
                    Name = system ? "System sounds" : NiceName(display, exe, (int)pid),
                };
                byKey[key] = app;
            }
            if (control is ISimpleAudioVolume volume) app.Volumes.Add(volume);
            if (control is IAudioMeterInformation meter) app.Meters.Add(meter);
        }
    }

    private static bool ProcessExists(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception) { return false; }
    }

    private static string NiceName(string display, string? exe, int pid)
    {
        if (!string.IsNullOrWhiteSpace(display) && !display.StartsWith('@')) return display;
        if (exe != null)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            }
            catch (Exception) { }
            return Path.GetFileNameWithoutExtension(exe);
        }
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception) { return "App"; }
    }

    private static string? FriendlyName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0, out IPropertyStore store) != 0) return null;
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            if (store.GetValue(ref key, out PROPVARIANT value) != 0) return null;
            try { return value.vt == 31 ? Marshal.PtrToStringUni(value.pointer) : null; }  // VT_LPWSTR
            finally { PropVariantClear(ref value); }
        }
        catch (Exception) { return null; }
    }

    /// <summary>Every playback and recording endpoint, also disabled / unplugged ones (state says which).</summary>
    public static List<AudioEndpointInfo> Endpoints()
    {
        var list = new List<AudioEndpointInfo>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        foreach (var flow in new[] { EDataFlow.Render, EDataFlow.Capture })
        {
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(flow, ERole.Multimedia, out IMMDevice def) == 0 && def != null && def.GetId(out string did) == 0) defaultId = did;
            if (enumerator.EnumAudioEndpoints(flow, 0x0F, out IntPtr ptr) != 0 || ptr == IntPtr.Zero) continue;
            var collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(ptr);
            Marshal.Release(ptr);
            if (collection.GetCount(out int count) != 0) continue;
            for (int i = 0; i < count; i++)
            {
                if (collection.Item(i, out IMMDevice device) != 0 || device == null) continue;
                try
                {
                    device.GetId(out string id);
                    device.GetState(out int state);
                    string name = "", adapter = "", desc = "", instance = "";
                    int rate = 0, channels = 0, bits = 0;
                    if (device.OpenPropertyStore(0, out IPropertyStore store) == 0)
                    {
                        name = StringProp(store, "a45c254e-df1c-4efd-8020-67d146a850e0", 14) ?? "";
                        desc = StringProp(store, "a45c254e-df1c-4efd-8020-67d146a850e0", 2) ?? "";
                        adapter = StringProp(store, "026e516e-b814-414b-83cd-856d6fef4822", 2) ?? "";
                        // Instance id of the hardware behind the endpoint, e.g. "{1}.USB\VID_4C4A&PID_4155&MI_00\...".
                        instance = StringProp(store, "b3f8fa53-0004-438e-9003-51a46e139bfc", 2) ?? "";
                        (rate, channels, bits) = FormatProp(store);
                    }
                    var (vid, pid) = ParseUsbIds(instance);
                    list.Add(new AudioEndpointInfo(name, adapter, desc, flow == EDataFlow.Capture, StateName(state), id == defaultId,
                        RedactInstance(instance), vid, pid, rate, channels, bits));
                }
                catch (Exception ex)
                {
                    Log.Error("Audio endpoint", ex);
                }
            }
        }
        return list;
    }

    public static string StateName(int state) => state switch
    {
        1 => "Active", 2 => "Disabled", 4 => "Not present", 8 => "Unplugged", _ => $"State {state}",
    };

    public static (int Vid, int Pid) ParseUsbIds(string? instance) => AudioIds.Parse(instance);

    public static string RedactInstance(string instance) => AudioIds.Redact(instance);

    private static string? StringProp(IPropertyStore store, string fmtid, int pid)
    {
        var key = new PROPERTYKEY { fmtid = new Guid(fmtid), pid = pid };
        if (store.GetValue(ref key, out PROPVARIANT value) != 0) return null;
        try { return value.vt == 31 ? Marshal.PtrToStringUni(value.pointer) : null; }
        finally { PropVariantClear(ref value); }
    }

    /// <summary>PKEY_AudioEngine_DeviceFormat: a WAVEFORMATEX(TENSIBLE) blob.</summary>
    private static (int Rate, int Channels, int Bits) FormatProp(IPropertyStore store)
    {
        var key = new PROPERTYKEY { fmtid = new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), pid = 0 };
        if (store.GetValue(ref key, out PROPVARIANT value) != 0) return (0, 0, 0);
        try
        {
            if (value.vt != 65 || value.blobSize < 16 || value.blobData == IntPtr.Zero) return (0, 0, 0);  // VT_BLOB
            int channels = Marshal.ReadInt16(value.blobData, 2);
            int rate = Marshal.ReadInt32(value.blobData, 4);
            int bits = Marshal.ReadInt16(value.blobData, 14);
            return (rate, channels, bits);
        }
        finally { PropVariantClear(ref value); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    /// <summary>The executable of a process, also for elevated ones (limited query rights suffice).</summary>
    public static string? ExePath(int pid)
    {
        if (pid <= 4) return null;
        IntPtr h = OpenProcess(0x1000, false, pid);  // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    // ---- COM declarations (vtable order matters) -------------------------------------------------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    private enum EDataFlow { Render, Capture, All }
    private enum ERole { Console, Multimedia, Communications }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
        [FieldOffset(8)] public uint blobSize;
        [FieldOffset(16)] public IntPtr blobData;
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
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
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
    [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
    [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr data);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, ref Guid context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig] int GetPeakValue(out float peak);
}
