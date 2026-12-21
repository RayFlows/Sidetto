/*
 * 文件职责：在「远程连接与主桌面」里按应用排列恢复选项、权限提示和说明。
 * 生命周期：窗口启动时读取设置，进入子页时创建控件。返回总览只释放界面，保留本次连接的恢复进度。
 * 功能边界：Windows、UU 和 ToDesk 的设置分别读取，任何一项读取失败都不影响其他项。
 */
using System.Security;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly Func<RemoteAppInstallations> _readRemoteApps;
    private RemoteAppInstallations _remoteApps;

    /// <summary>在首次会话检查前读取远程设置。保存失败时，重新打开子页仍显示本次运行中的选择。</summary>
    private void ReadRemoteSettings()
    {
        _remoteApps = _readRemoteApps();
        try { _recoveryRequested = RecoveryPreferences.Read(_settingsKey); }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            Shown += (_, _) => AppendLog(UiText.RecoveryReadError, LogLevel.Warning);
        }
        try { _remotePreferences = RemoteControlPreferences.Read(_settingsKey); }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            Shown += (_, _) => AppendLog(UiText.UuReadError, LogLevel.Warning);
        }
        try { _toDeskRequested = ToDeskPreferences.Read(_settingsKey); }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            Shown += (_, _) => AppendLog(UiText.ToDeskReadError, LogLevel.Warning);
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(_settingsKey);
            _hideUuReminder = key?.GetValue("HideUuReminder") is 1;
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        { Shown += (_, _) => AppendLog(UiText.UuPreferenceError, LogLevel.Warning); }
    }

    /// <summary>按本次运行的状态建立设置页。会话轮询可以在页面关闭期间继续更新恢复目标。</summary>
    private void AddRemoteSettings(TableLayoutPanel options)
    {
        _remoteApps = _readRemoteApps();
        options.SuspendLayout();
        AddRecoverySettings(options);
        AddRemoteControlSettings(options);
        AddToDeskSettings(options);
        AddRemoteHeading(options, UiText.Sunlogin, RemoteAppIcon.Sunlogin(), null, null, _remoteApps.Sunlogin);
        AddRemoteNote(options, string.Format(UiText.SunloginHint, Program.DisplayName),
            _remoteApps.Sunlogin);
        options.Disposed += (_, _) =>
        {
            _recoverParent = _keepUuMain = _autoRestoreUu = _autoRestoreToDesk = null;
            _recoveryWarning = _uuPrivilegeWarning = _toDeskWarning = null;
            _restoreUu = _enableUuReminder = null;
        };
        options.ResumeLayout(true);
    }

    /// <summary>未安装时仍可阅读说明，颜色与禁用的开关一致。</summary>
    private void AddRemoteNote(TableLayoutPanel options, string note, bool installed)
    {
        var caption = SettingsCaption.Footnote(note, _labelFont);
        if (!installed) caption.ForeColor = SystemColors.GrayText;
        options.Controls.Add(caption);
    }

    /// <summary>第三方应用在标题右侧显示安装状态。Windows 远程桌面保留原来的说明入口。</summary>
    private PaperInfoButton? AddRemoteHeading(TableLayoutPanel options, string name, RemoteAppIcon icon,
        string? warningName, PaperInfoButton? info, bool? installed = null)
    {
        var heading = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        DrawerMetrics.Margin(heading, 0, options.Controls.Count == 0 ? 0 : SectionGap, 0, 6);
        // 标题和右侧状态共用一行，较大的字号允许标题折行。
        icon.Enabled = installed != false;
        var title = new SettingsCaption { Text = name, Font = _sectionFont,
            ForeColor = installed == false ? SystemColors.GrayText : TextOnLight,
            AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        heading.Controls.Add(icon, 0, 0);
        heading.Controls.Add(title, 1, 0);
        PaperInfoButton? warning = null;
        if (warningName != null)
        {
            warning = PaperInfoButton.PrivilegeWarning(_drawerArrowFont, _labelFont, warningName, AdministratorPrivilegeHint);
            DrawerMetrics.Margin(warning, 0, 0, 0, 0);
            heading.Controls.Add(warning, 2, 0);
        }
        if (installed.HasValue)
        {
            var status = new SettingsCaption
            {
                Text = installed.Value ? UiText.Installed : UiText.NotInstalled, Font = _labelFont,
                ForeColor = installed.Value ? PaperFieldSurface.EditableInk : SystemColors.GrayText,
                AutoSize = true, Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight
            };
            DrawerMetrics.Margin(status, 4, 0, PaperFieldSurface.TextInset, 0);
            heading.Controls.Add(status, 3, 0);
        }
        else if (info != null)
        {
            DrawerMetrics.Margin(info, 0, 0, 8, 0);
            heading.Controls.Add(info, 3, 0);
        }
        options.Controls.Add(heading);
        return warning;
    }
}
