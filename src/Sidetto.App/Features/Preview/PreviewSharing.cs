/*
 * 文件职责：两个预览窗口共用的声音与剪贴板设置。
 * 音量合成器只管主桌面播放，剪贴板在下一次连接时交给 RDP 协商。
 */
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class PreviewSharing : IDisposable
{
    private readonly WindowsPlayback _playback = new();
    private readonly ChildSessionPreviewControl _preview;
    private IPreviewPreferences _preferences;
    private readonly Action<string, LogLevel> _log;
    private readonly CheckBox _clipboard;
    private readonly CheckBox _mute;
    private long _nextCheck;
    private bool _deviceUnavailable;

    /// <summary>把窗口开关与实际连接选项绑定。创建首页时不访问音频设备。</summary>
    internal PreviewSharing(ChildSessionPreviewControl preview, IPreviewPreferences preferences,
        CheckBox mute, CheckBox clipboard, Action<string, LogLevel> log)
    {
        _clipboard = clipboard;
        _mute = mute;
        _preview = preview;
        _preferences = preferences;
        _log = log;
        mute.Checked = preferences.Muted;
        clipboard.Checked = preview.ShareClipboard = preferences.ShareClipboard;
        mute.CheckedChanged += ChangeMute;
        clipboard.CheckedChanged += ChangeClipboard;
        preview.Disposed += (_, _) => Dispose();
    }

    /// <summary>切换账户只回填开关和下次连接参数，不触发保存或访问播放设备。</summary>
    internal void SetPreferences(IPreviewPreferences preferences, bool blocked)
    {
        _preferences = preferences;
        _mute.CheckedChanged -= ChangeMute;
        try { _mute.Checked = preferences.Muted; }
        finally { _mute.CheckedChanged += ChangeMute; }
        SetClipboardBlocked(blocked);
    }

    /// <summary>切换账户时只更新控件和下次重定向参数，不覆盖主桌面偏好。</summary>
    internal void SetClipboardBlocked(bool blocked)
    {
        _clipboard.CheckedChanged -= ChangeClipboard;
        try
        {
            _clipboard.Enabled = !blocked;
            _clipboard.Checked = _preview.ShareClipboard = !blocked && _preferences.ShareClipboard;
        }
        finally { _clipboard.CheckedChanged += ChangeClipboard; }
    }

    /// <summary>按当前播放设置准备声音。</summary>
    internal void Prepare()
    {
        _nextCheck = 0;
        ApplyVolume(_preferences.Muted);
    }

    /// <summary>只在连接期间检查默认播放设备，避免覆盖用户在音量合成器里临时做的调整。</summary>
    internal void Observe(bool disconnected)
    {
        if (disconnected)
        {
            _playback.Dispose();
            return;
        }
        if (Environment.TickCount64 < _nextCheck) return;
        _nextCheck = Environment.TickCount64 + 2000;
        ApplyVolume(_preferences.Muted, deviceChangeOnly: true);
    }

    /// <summary>设备不可用时只记一次提醒，设备恢复后自动重试之前的选择。</summary>
    private bool ApplyVolume(bool muted, bool deviceChangeOnly = false)
    {
        try
        {
            _playback.Apply(muted, deviceChangeOnly);
            _deviceUnavailable = false;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            if (!_deviceUnavailable || !deviceChangeOnly) _log(ex.Message, LogLevel.Warning);
            _deviceUnavailable = true;
            return false;
        }
    }

    /// <summary>首页只记住设置，连接中立即切换当前进程的静音状态。</summary>
    private void ChangeMute(object? sender, EventArgs e)
    {
        bool muted = ((CheckBox)sender!).Checked;
        bool saved = _preferences.SaveMuted(muted);
        if (_preview.GetConnectionState() == RdpPreviewConnectionState.Disconnected || ApplyVolume(muted))
            _log(muted ? UiText.SessionMuted : UiText.AudioLocal, LogLevel.Info);
        if (!saved) _log(UiText.AudioNotSaved, LogLevel.Warning);
    }

    /// <summary>连接期间只变更下次使用的设置，应用不会主动断开正在运行的预览。</summary>
    private void ChangeClipboard(object? sender, EventArgs e)
    {
        var toggle = (CheckBox)sender!;
        if (!_preferences.SaveClipboard(toggle.Checked))
        {
            toggle.CheckedChanged -= ChangeClipboard;
            toggle.Checked = _preferences.ShareClipboard;
            toggle.CheckedChanged += ChangeClipboard;
            _log(UiText.ClipboardNotSaved, LogLevel.Warning);
            return;
        }
        _preview.ShareClipboard = toggle.Checked;
        _log(toggle.Checked ? UiText.ClipboardOn : UiText.ClipboardOff, LogLevel.Info);
    }

    /// <summary>关闭预览时交还本机音频接口。</summary>
    public void Dispose() => _playback.Dispose();
}
