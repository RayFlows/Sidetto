/*
 * 文件职责：在「远程连接与主桌面」里提供 ToDesk 的持续恢复选项，开启时确认可能中断任务。
 * 运行范围：只在本窗口已连接并核验子会话时观察。远控期间的桌面切换由 ToDesk 自己完成。
 */
using System.Security;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private static string ToDeskNote =>
        string.Format(UiText.ToDeskHelp, Program.DisplayName);
    private static string ToDeskBrief =>
        string.Format(UiText.ToDeskBrief, Program.DisplayName);
    private bool _toDeskRequested;
    private SettingsSwitch? _autoRestoreToDesk;
    private PaperInfoButton? _toDeskWarning;

    /// <summary>关闭设置页后，仍按当前窗口的权限和用户选择检查 ToDesk。</summary>
    private bool ToDeskAvailable => _remoteApps.ToDesk && _access.RemoteRecovery(_administrator == true, _singleUseLogin);
    internal bool ToDeskEnabled => ToDeskAvailable && _toDeskRequested;

    /// <summary>远控每次新连都可能重新选择桌面。其他设备已在主桌面时保留现有连接。</summary>
    private void AddToDeskSettings(TableLayoutPanel options)
    {
        _toDeskWarning = AddRemoteHeading(options, "ToDesk", RemoteAppIcon.ToDesk(),
            UiText.ToDeskPermission, null, _remoteApps.ToDesk);
        var list = new SettingsList();
        _autoRestoreToDesk = new SettingsSwitch(UiText.AutoRestoreExperimental, _bodyFont,
            new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.ToDeskAuto,
                ToDeskNote));
        list.AddRow(_autoRestoreToDesk);
        options.Controls.Add(list);
        AddRemoteNote(options, ToDeskBrief, _remoteApps.ToDesk);
        ApplyToDeskPrivilege();
    }

    /// <summary>恢复保存的偏好时不弹确认窗，普通权限只限制本次运行。</summary>
    private void ApplyToDeskPrivilege()
    {
        if (_autoRestoreToDesk == null || _toDeskWarning == null) return;
        _autoRestoreToDesk.CheckedChanged -= ChangeToDeskPreference;
        _autoRestoreToDesk.Checked = ToDeskEnabled;
        _autoRestoreToDesk.Enabled = ToDeskAvailable && !_remoteControl.Active;
        _autoRestoreToDesk.AccessibleDescription = !_remoteApps.ToDesk ? UiText.ToDeskMissing :
            ToDeskAvailable ? ToDeskNote : AdministratorPrivilegeHint;
        _toDeskWarning.Visible = _remoteApps.ToDesk && _administrator != true;
        _autoRestoreToDesk.CheckedChanged += ChangeToDeskPreference;
    }

    /// <summary>只在打开开关时确认一次。取消后保持关闭，运行中无需在主桌面再次确认。</summary>
    private void ChangeToDeskPreference(object? sender, EventArgs e)
    {
        if (_autoRestoreToDesk == null) return;
        bool enable = _autoRestoreToDesk.Checked;
        if (!ToDeskAvailable || _remoteControl.Active ||
            (enable && !PaperDialog.Confirm(this, UiText.ToDeskPrompt,
                string.Format(UiText.ToDeskDetails, Program.DisplayName), UiText.Enable)))
        {
            ApplyToDeskPrivilege();
            return;
        }
        if (!ToDeskAvailable || _remoteControl.Active || IsDisposed)
        {
            ApplyToDeskPrivilege();
            return;
        }
        _toDeskRequested = enable;
        _remoteControl.CancelToDeskCheck();
        try { ToDeskPreferences.Write(_settingsKey, enable); }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            AppendLog(UiText.ToDeskSaveError, LogLevel.Warning);
        }
        AppendLog(enable ? UiText.ToDeskEnabled : UiText.ToDeskDisabled);
    }
}
