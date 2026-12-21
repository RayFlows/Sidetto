/*
 * 文件职责：在主桌面控制当前进程的播放静音。连接前先打开音频会话，
 * 让 RDP 开始播放时就沿用设定。设备改变后再给新的输出设备应用一次。
 */
using System.Runtime.InteropServices;

namespace Sidetto.Windows.Platform.Windows;

/// <summary>使用 Windows 音量合成器的进程音频会话。所有调用和释放都在窗口线程完成。</summary>
public sealed class WindowsPlayback : IDisposable
{
    private IDevices? _devices;
    private IVolume? _volume;
    private string? _deviceId;

    /// <summary>切换静音时不修改音量值。轮询时只在输出设备变化后重新设置。</summary>
    public void Apply(bool muted, bool deviceChangeOnly = false)
    {
        try
        {
            if (_devices == null)
            {
                // 直接请求接口，避免同一宿主里其他音频库声明了相同 CLSID 的不同托管类。
                var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
                var iid = typeof(IDevices).GUID;
                CoCreateInstance(ref clsid, 0, 1, ref iid, out _devices);
            }
            _devices.GetDefaultAudioEndpoint(0, 1, out var device);
            try
            {
                device.GetId(out var id);
                if (_deviceId != id || _volume == null)
                {
                    CloseVolume();
                    var iid = typeof(ISessions).GUID;
                    device.Activate(ref iid, 23, 0, out var manager);
                    // 空 GUID + 非跨进程会话只对应当前应用，不能改成设备的主音量接口。
                    try { manager.GetSimpleAudioVolume(0, 0, out _volume); }
                    finally { Marshal.ReleaseComObject(manager); }
                    _deviceId = id;
                }
                else if (deviceChangeOnly) return;
                _volume.SetMute(muted, 0);
                _volume.GetMute(out bool actual);
                if (actual != muted) throw new InvalidOperationException(UiText.AudioError);
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        catch (Exception ex) when (ex is ExternalException or InvalidCastException or InvalidOperationException)
        {
            Dispose();
            throw new InvalidOperationException(UiText.AudioDeviceUnavailable, ex);
        }
    }

    /// <summary>释放原输出设备的音频会话。</summary>
    private void CloseVolume()
    {
        if (_volume != null) Marshal.ReleaseComObject(_volume);
        _volume = null;
        _deviceId = null;
    }

    /// <summary>释放由本窗口打开的 Core Audio 接口。</summary>
    public void Dispose()
    {
        CloseVolume();
        if (_devices != null) Marshal.ReleaseComObject(_devices);
        _devices = null;
    }

    // 以下按 Windows SDK 的 MMDevice、IAudioSessionManager、ISimpleAudioVolume 接口顺序声明。
    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out IDevices devices);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices
    {
        void EnumAudioEndpoints(int flow, uint mask, out nint collection);
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(ref Guid iid, uint context, nint parameters, out ISessions manager);
        void OpenPropertyStore(uint access, out nint store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions
    {
        void GetAudioSessionControl(nint guid, uint flags, out nint control);
        void GetSimpleAudioVolume(nint guid, uint flags, out IVolume volume);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVolume
    {
        void SetMasterVolume(float level, nint context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
