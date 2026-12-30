using System.Runtime.InteropServices;

namespace MiniDock;

/// <summary>系統預設播放裝置的音量。每次都重新取得裝置，所以插拔耳機後仍然正確。</summary>
static class Audio
{
    /// <summary>0～1；沒有播放裝置則為 null。</summary>
    public static float? Volume
    {
        get => Use(v => { v.GetMasterVolumeLevelScalar(out float level); return level; });
        set => Use(v => { v.SetMasterVolumeLevelScalar(Math.Clamp(value ?? 0, 0, 1), default); return 0; });
    }

    public static bool Muted
    {
        get => Use(v => { v.GetMute(out bool muted); return muted ? 1 : 0; }) == 1;
        set => Use(v => { v.SetMute(value, default); return 0; });
    }

    static float? Use(Func<IAudioEndpointVolume, float> action)
    {
        object? enumerator = null, volume = null;
        IMMDevice? device = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            ((IMMDeviceEnumerator)enumerator!).GetDefaultAudioEndpoint(0, 1, out device);
            device.Activate(typeof(IAudioEndpointVolume).GUID, 1, 0, out volume);
            return action((IAudioEndpointVolume)volume);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
        finally { foreach (var o in new[] { volume, device, enumerator }) if (o != null) Marshal.ReleaseComObject(o); }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { void EnumAudioEndpoints(); void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { void Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(); void UnregisterControlChangeNotify(); void GetChannelCount(); void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar(float level, [MarshalAs(UnmanagedType.LPStruct)] Guid context);
        void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(); void SetChannelVolumeLevelScalar(); void GetChannelVolumeLevel(); void GetChannelVolumeLevelScalar();
        void SetMute(bool mute, [MarshalAs(UnmanagedType.LPStruct)] Guid context);
        void GetMute(out bool mute);
    }
}
