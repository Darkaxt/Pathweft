using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's MicrophoneFeature.cs, SpeakerFeature.cs and PlaySoundAutomationStep.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class AutomationSound
{
#if DEBUG
    internal static bool? HasMicrophoneForVerification;
    internal static bool? HasSpeakersForVerification;
    internal static bool? MicrophoneMutedForVerification;
    internal static bool? SpeakersMutedForVerification;
    internal static Func<string, bool> SoundFileExistsForVerification;
#endif

    internal static bool HasMicrophone()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return HasMicrophoneForVerification == true;
#endif
        return CountEndpoints(FlowCapture) > 0;
    }

    internal static bool? IsMicrophoneMuted()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null || MicrophoneMutedForVerification.HasValue)
            return HasMicrophone() ? (MicrophoneMutedForVerification ?? false) : null;
#endif
        if (!HasMicrophone()) return null;
        bool allMuted = true, any = false;
        ForEachEndpoint(FlowCapture, v =>
        {
            if (v.GetMute(out bool m) == 0) { any = true; if (!m) allMuted = false; }
            return 0;
        });
        return any ? allMuted : null;
    }

    internal static string SetMicrophoneMuted(bool mute)
    {
        if (!HasMicrophone()) return "No active microphone was found.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            MicrophoneMutedForVerification = mute;
            AutomationSteps.CallsForVerification.Add($"sound.microphone {(mute ? "mute" : "unmute")}");
            return null;
        }
#endif
        bool ok = ForEachEndpoint(FlowCapture, v => v.SetMute(mute, Guid.Empty));
        if (ok) _ = Thermals.LaptopClient.SetKeyLightAsync("microphone", mute);
        return ok ? null : "The microphone state could not be changed.";
    }

    internal static bool HasSpeakers()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return HasSpeakersForVerification == true;
#endif
        return WithDefaultRenderEndpoint(_ => 0);
    }

    internal static bool? IsSpeakersMuted()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null || SpeakersMutedForVerification.HasValue)
            return HasSpeakers() ? (SpeakersMutedForVerification ?? false) : null;
#endif
        bool muted = false;
        return WithDefaultRenderEndpoint(v => v.GetMute(out muted)) ? muted : null;
    }

    internal static string SetSpeakersMuted(bool mute)
    {
        if (!HasSpeakers()) return "No active speaker was found.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            SpeakersMutedForVerification = mute;
            AutomationSteps.CallsForVerification.Add($"sound.speakers {(mute ? "mute" : "unmute")}");
            return null;
        }
#endif
        bool ok = WithDefaultRenderEndpoint(v => v.SetMute(mute, Guid.Empty));
        if (ok) _ = Thermals.LaptopClient.SetKeyLightAsync("speakers", mute);
        return ok ? null : "The speaker state could not be changed.";
    }

    /// KEY-03: registers Windows' own IAudioEndpointVolumeCallback on all active capture endpoints and the default render
    /// endpoint, plus IMMNotificationClient to re-attach on device changes. Runs setup on a worker thread, syncs key lights
    /// once at start, and fires onChanged only when the effective mute state changes (never on volume-only notifications).
    internal static IDisposable WatchMuteChanges(Action<string, bool> onChanged) => new SoundMuteWatcher(onChanged);

    sealed class SoundMuteWatcher : IDisposable
    {
        readonly object sync = new();
        readonly Action<string, bool> onChanged;
        readonly List<(IAudioEndpointVolume Volume, VolumeCallback Callback)> hooks = [];
        IMMDeviceEnumerator enumerator;
        DeviceNotifyClient notifyClient;
        bool? lastMicMuted, lastSpkMuted;
        bool disposed;
        int reattachQueued;

        internal SoundMuteWatcher(Action<string, bool> onChanged)
        {
            this.onChanged = onChanged;
            ThreadPool.QueueUserWorkItem(_ => Initialize());
        }

        void Initialize()
        {
            lock (sync)
            {
                if (disposed) return;
                try
                {
                    enumerator = CreateEnumerator();
                    if (enumerator != null)
                    {
                        notifyClient = new DeviceNotifyClient(ScheduleReattach);
                        enumerator.RegisterEndpointNotificationCallback(notifyClient);
                    }
                }
                catch (Exception) { }
            }
            AttachAll(initialSync: true);
        }

        void ScheduleReattach()
        {
            if (Interlocked.Exchange(ref reattachQueued, 1) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Interlocked.Exchange(ref reattachQueued, 0);
                AttachAll(initialSync: false);
            });
        }

        void AttachAll(bool initialSync)
        {
            lock (sync)
            {
                if (disposed) return;
                DetachHooksLocked();
                var en = enumerator ?? CreateEnumerator();
                if (en == null) return;
                try
                {
                    AttachAllCaptureLocked(en);
                    AttachDefaultRenderLocked(en);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
                finally
                {
                    if (!ReferenceEquals(en, enumerator))
                        try { Marshal.ReleaseComObject(en); } catch (Exception) { }
                }
            }

            bool? mic = IsMicrophoneMuted();
            bool? spk = IsSpeakersMuted();
            lock (sync)
            {
                lastMicMuted = mic;
                lastSpkMuted = spk;
            }
            if (initialSync)
            {
                if (mic is bool m) _ = Thermals.LaptopClient.SetKeyLightAsync("microphone", m);
                if (spk is bool s) _ = Thermals.LaptopClient.SetKeyLightAsync("speakers", s);
            }
        }

        void AttachAllCaptureLocked(IMMDeviceEnumerator en)
        {
            if (en.EnumAudioEndpoints(FlowCapture, DeviceStateActive, out var collection) != 0 || collection == null) return;
            try
            {
                if (collection.GetCount(out uint count) != 0) return;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device == null) continue;
                    try { AttachDeviceLocked(device, iid, "microphone"); }
                    finally { Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(collection); }
        }

        void AttachDefaultRenderLocked(IMMDeviceEnumerator en)
        {
            if (en.GetDefaultAudioEndpoint(FlowRender, RoleMultimedia, out var device) != 0 || device == null) return;
            try { AttachDeviceLocked(device, typeof(IAudioEndpointVolume).GUID, "speakers"); }
            finally { Marshal.ReleaseComObject(device); }
        }

        void AttachDeviceLocked(IMMDevice device, Guid iid, string key)
        {
            if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj) != 0 || obj is not IAudioEndpointVolume volume) return;
            var cb = new VolumeCallback(() => OnVolumeNotify(key));
            if (volume.RegisterControlChangeNotify(cb) == 0)
                hooks.Add((volume, cb));
            else
                Marshal.ReleaseComObject(volume);
        }

        void OnVolumeNotify(string key)
        {
            // Never block the Core Audio callback thread.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool? now = key == "microphone" ? IsMicrophoneMuted() : IsSpeakersMuted();
                if (now is not bool muted) return;
                bool changed = false;
                lock (sync)
                {
                    if (disposed) return;
                    if (key == "microphone" && lastMicMuted != muted) { lastMicMuted = muted; changed = true; }
                    else if (key == "speakers" && lastSpkMuted != muted) { lastSpkMuted = muted; changed = true; }
                }
                if (changed) onChanged(key, muted);
            });
        }

        void DetachHooksLocked()
        {
            foreach (var (volume, cb) in hooks)
            {
                try { volume.UnregisterControlChangeNotify(cb); } catch (Exception) { }
                try { Marshal.ReleaseComObject(volume); } catch (Exception) { }
            }
            hooks.Clear();
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                DetachHooksLocked();
                if (enumerator != null)
                {
                    if (notifyClient != null)
                        try { enumerator.UnregisterEndpointNotificationCallback(notifyClient); } catch (Exception) { }
                    try { Marshal.ReleaseComObject(enumerator); } catch (Exception) { }
                    enumerator = null;
                    notifyClient = null;
                }
            }
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class VolumeCallback(Action notify) : IAudioEndpointVolumeCallback
        {
            public int OnNotify(IntPtr notifyData) { notify(); return 0; }
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class DeviceNotifyClient(Action changed) : IMMNotificationClient
        {
            public int OnDeviceStateChanged(string deviceId, uint newState) { changed(); return 0; }
            public int OnDeviceAdded(string deviceId) { changed(); return 0; }
            public int OnDeviceRemoved(string deviceId) { changed(); return 0; }
            public int OnDefaultDeviceChanged(int flow, int role, string deviceId) { changed(); return 0; }
            public int OnPropertyValueChanged(string deviceId, IntPtr key) => 0;
        }
    }

    internal static string SetVolume(int percent)
    {
        if (percent < 0 || percent > 100) return "Volume must be between 0 and 100%.";
        if (!HasSpeakers()) return "No active speaker was found.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"sound.volume {percent}");
            return null;
        }
#endif
        float scalar = Math.Clamp(percent / 100f, 0f, 1f);
        return WithDefaultRenderEndpoint(v => v.SetMasterVolumeLevelScalar(scalar, Guid.Empty)) ? null : "The speaker volume could not be changed.";
    }

    internal static async Task<string> PlayAsync(string path, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Choose a sound file to play.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            bool exists = SoundFileExistsForVerification != null ? SoundFileExistsForVerification(path) : File.Exists(path);
            if (!exists) return "The sound file was not found.";
            AutomationSteps.CallsForVerification.Add($"sound.play {path}");
            return null;
        }
#endif
        if (!File.Exists(path)) return "The sound file was not found.";
        using var stop = cancel.Register(() => PlaySound(null, IntPtr.Zero, 0));
        bool ok = await Task.Run(() => PlaySound(path, IntPtr.Zero, SndFilename | SndSync | SndNoDefault), cancel).ConfigureAwait(false);
        return ok ? null : "The sound file could not be played.";
    }

    static int CountEndpoints(int flow)
    {
        try
        {
            var enumerator = CreateEnumerator();
            if (enumerator == null) return 0;
            try
            {
                if (enumerator.EnumAudioEndpoints(flow, DeviceStateActive, out var collection) != 0 || collection == null) return 0;
                try { return collection.GetCount(out uint count) == 0 ? (int)count : 0; }
                finally { Marshal.ReleaseComObject(collection); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    static bool WithDefaultRenderEndpoint(Func<IAudioEndpointVolume, int> apply)
    {
        try
        {
            var enumerator = CreateEnumerator();
            if (enumerator == null) return false;
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(FlowRender, RoleMultimedia, out var device) != 0 || device == null) return false;
                try
                {
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj) != 0 || obj is not IAudioEndpointVolume volume) return false;
                    try { return apply(volume) == 0; }
                    finally { Marshal.ReleaseComObject(volume); }
                }
                finally { Marshal.ReleaseComObject(device); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    static bool ForEachEndpoint(int flow, Func<IAudioEndpointVolume, int> apply)
    {
        try
        {
            var enumerator = CreateEnumerator();
            if (enumerator == null) return false;
            try
            {
                if (enumerator.EnumAudioEndpoints(flow, DeviceStateActive, out var collection) != 0 || collection == null) return false;
                try
                {
                    if (collection.GetCount(out uint count) != 0 || count == 0) return false;
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    bool any = false;
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out var device) != 0 || device == null) continue;
                        try
                        {
                            if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj) != 0 || obj is not IAudioEndpointVolume volume) continue;
                            try { if (apply(volume) == 0) any = true; }
                            finally { Marshal.ReleaseComObject(volume); }
                        }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                    return any;
                }
                finally { Marshal.ReleaseComObject(collection); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(MmDeviceEnumeratorClsid);
        return type != null ? Activator.CreateInstance(type) as IMMDeviceEnumerator : null;
    }

    const int FlowRender = 0, FlowCapture = 1, RoleMultimedia = 1;
    const uint DeviceStateActive = 1, ClsctxAll = 23;
    const uint SndSync = 0x0, SndNoDefault = 0x2, SndFilename = 0x20000;
    static readonly Guid MmDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient client);
    }
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key);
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
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify([MarshalAs(UnmanagedType.Interface)] IAudioEndpointVolumeCallback notify);
        [PreserveSig] int UnregisterControlChangeNotify([MarshalAs(UnmanagedType.Interface)] IAudioEndpointVolumeCallback notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, [MarshalAs(UnmanagedType.LPStruct)] Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr notifyData);
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    static extern bool PlaySound(string sound, IntPtr module, uint flags);
}
