/*
 * 文件名称：ParchmentPreviewForm.Environment.cs
 * 文件职责：展示宿主权限、本机 Windows 版本、远程桌面和凭据状态，响应用户的子会话启用请求。
 * 采样方式：在窗口可见时检查服务和预览控件，在窗口激活或凭据变更时检查保存项。
 * 操作边界：环境检查只读，用户点击启用后才调用 Windows 子会话配置接口并复查开关。
 *   首页不试登录、不启动服务，诊断信息不含账户或密码。
 */

using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private long _nextRdpCheck;
    private bool _checkingService;
    private bool _rdpPrepared;
    private bool? _childSessionsEnabled;
    private bool ConnectionEnvironmentReady => _rdpPrepared && _childSessionsEnabled == true;
    private bool _enablingChildSessions;
    private Label? _privilegeIcon, _privilegeText;
    private bool? _administrator;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Action<string> WriteWindowsClipboard { private get; set; } = Clipboard.SetText;
    private static string AdministratorPrivilegeHint => UiText.RequiresAdmin;

    /// <summary>
    /// 主窗口初始化后读取一次本次进程的权限。将读取失败单独显示，供用户区分权限未知和普通权限。
    /// </summary>
    private void RefreshPrivilegeCheck()
    {
        bool? administrator;
        try { administrator = StartupElevation.IsAdministrator(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            administrator = null;
        }
        DisplayPrivilegeCheck(administrator);
    }

    /// <summary>
    /// 首页和活动日志给出同一条权限提示。状态文字可由屏幕阅读器读取，悬停可查看恢复建议。
    /// </summary>
    internal void DisplayPrivilegeCheck(bool? administrator)
    {
        _administrator = administrator;
        ApplyRecoveryPrivilege(administrator == true);
        ApplyRemoteControlPrivilege();
        ApplyToDeskPrivilege();
        RefreshAssistantSettings();
        if (_startupInventoryRow != null && _startupPrivilegeWarning != null)
        {
            bool allowed = administrator == true;
            _startupInventoryRow.Enabled = allowed;
            _startupInventoryRow.AccessibleDescription = allowed ? null : AdministratorPrivilegeHint;
            _startupPrivilegeWarning.Visible = !allowed;
        }
        if (_privilegeText is null) return;
        var (level, status, detail) = administrator switch
        {
            true => (CheckResult.Ok, UiText.Administrator, string.Format(UiText.AdminActive, Program.DisplayName)),
            false => (CheckResult.Warn, UiText.StandardUser, UiText.StandardActive),
            null => (CheckResult.Warn, UiText.AdminUnknown, UiText.AdminCheckFailed),
        };
        SetEnvironmentCheck(_privilegeIcon, _privilegeText, level, status, detail);
        _privilegeText.AccessibleDescription = detail;
        if (level == CheckResult.Warn) AppendLog(string.Format(UiText.Detail, status, detail), LogLevel.Warning);
    }

    /// <summary>
    /// 窗口首次显示后在后台查询 Windows 自报的本地化产品名。系统名称仅供识别，
    /// 查询失败时仍允许按实际能力连接，关闭窗口后不再回写控件。
    /// </summary>
    private async void ShowWindowsEdition()
    {
        if (_systemText is null) return;
        WindowsEdition? edition = null;
        try
        {
            edition = await Task.Run(WindowsEdition.Read);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException
                                       or System.Security.SecurityException or System.TimeoutException)
        {
            if (!IsDisposed && !Disposing) AppendLog(string.Format(UiText.VersionError, ex.Message), LogLevel.Warning);
        }
        if (!IsDisposed && !Disposing) DisplayWindowsEdition(edition);
    }

    /// <summary>版本文字只用于复制。两种账户分别提示兼容性，不改变实际连接条件或环境故障计数。</summary>
    internal void DisplayWindowsEdition(WindowsEdition? edition)
    {
        if (_systemText is null) return;
        string? specs = edition?.Feedback?.Specifications;
        bool complete = !string.IsNullOrWhiteSpace(specs);
        _systemText.Text = complete ? specs : edition?.Name ?? UiText.EditionUnknown;
        _systemText.LinkArea = new LinkArea(0, complete ? _systemText.Text.Length : 0);
        _systemText.TabStop = complete;
        _systemText.AccessibleDescription = complete ? UiText.CopySpecsHint : null;
        _commandHints.SetToolTip(_systemText, _systemText.AccessibleDescription);
        _desktopSupport.Apply(edition?.SupportsDesktopAccount == true);
        _separateSupport.Apply(edition?.SupportsSeparateAccount == true);
        if (edition?.Feedback is { } specsRead) AppendLog($"Windows {specsRead.Version}");
        RefreshHome();
    }

    /// <summary>点击版本文字或用键盘激活链接时复制当前显示的内容。提示只反馈结果，不需要再点一次。</summary>
    private void CopyWindowsVersion(object? sender, LinkLabelLinkClickedEventArgs e)
    {
        if (_systemText is null || _systemText.LinkArea.Length == 0 || e.Button != MouseButtons.Left) return;
        string message = WindowsFeedback.Copy(_systemText.Text, WriteWindowsClipboard);
        if (Visible && _systemText.Visible)
            _commandHints.Show(message, _systemText, _systemText.Width / 2, _systemText.Height, 1600);
    }

    /// <summary>区分开关关闭、已启用和无法查询三种状态。只有明确关闭时才提供启用操作。</summary>
    private void UpdateCapabilityCheck(bool? enabled)
    {
        _childSessionsEnabled = enabled;
        if (_enableChildButton is null) return;
        _enableChildButton.Visible = enabled == false;
        _enableChildButton.Enabled = !_enablingChildSessions;
        UpdateCheckItem(_checkCapabilityIcon, _checkCapabilityText,
            enabled == true ? CheckResult.Ok : CheckResult.Error,
            enabled switch { true => UiText.Enabled, false => UiText.Disabled, null => UiText.QueryFailed });
    }

    /// <summary>
    /// 响应首页的启用请求，操作期间锁住按钮。仅在 Windows 回报开关已经打开后显示成功。
    /// 取消管理员授权可重新发起操作，其他错误交由日志和系统提示显示。
    /// </summary>
    private async void EnableChildSessions(object? sender, EventArgs e)
    {
        if (_enablingChildSessions || _enableChildButton?.Visible != true) return;
        _enablingChildSessions = true;
        _enableChildButton.Enabled = false;
        try
        {
            if (!_sessionInspector.IsChildSessionsEnabled()) await _enableChildSessions();
            if (IsDisposed || Disposing) return;
            if (!_sessionInspector.IsChildSessionsEnabled())
                throw new InvalidOperationException(UiText.EnableRejected);
            AppendLog(UiText.SessionsEnabled);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            if (!IsDisposed) AppendLog(UiText.EnableCanceled, LogLevel.Warning);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            if (!IsDisposed) ShowError(UiText.EnableError, ex);
        }
        finally
        {
            _enablingChildSessions = false;
            if (!IsDisposed && !Disposing) RefreshSessionStatus();
        }
    }

    private sealed record CredentialPresence(LoginAccount Account, bool Saved);
    private readonly LatestRead<CredentialPresence> _presence = new();
    private LoginAccount? _checkedAccount;

    /// <summary>切回首页只查询保存项是否存在。先在界面线程绑定账户，后台不访问可变的账户选择或密码。</summary>
    private void RefreshCredentialCheck()
    {
        if (_checkCredentialText == null || _configureCredentialsButton == null) return;
        _presence.Invalidate();
        if (!_accounts.Access.Verified)
        {
            _checkedAccount = null;
            PresentCredentialCheck(false);
            return;
        }
        try
        {
            var account = _accounts.Selected;
            var exists = SelectedStore.HasSavedCredentials;
            if (_watchSessionChanges && IsHandleCreated)
            {
                if (_checkedAccount != account) PresentCredentialCheck(false);
                _checkedAccount = account;
                _ = ProbeCredentialsAsync(() => new(account, exists()));
            }
            else PresentCredentialCheck(exists());
        }
        catch (Exception ex) when (IsDisplayable(ex)) { PresentCredentialCheck(false, ex); }
    }

    /// <summary>正在排队时仅执行最后一次查询，已切换账户、失去归属或关闭的页面不接收结果。</summary>
    private async Task ProbeCredentialsAsync(Func<CredentialPresence> read)
    {
        bool Current() => !IsDisposed && !Disposing && IsHandleCreated && _accounts.Access.Verified &&
            _displayAccount == _accounts.Selected && _checkedAccount == _displayAccount;
        try
        {
            var result = await _presence.ReadAsync(read, refresh: true);
            if (result == null || !Current() || result.Account != _displayAccount) return;
            PresentCredentialCheck(result.Saved);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            if (!Current()) return;
            PresentCredentialCheck(false, ex);
        }
        UpdateChecks();
        RefreshHome();
    }

    /// <summary>未保存时保留连接入口，让用户在连接时填写；系统查询失败则单独报错。</summary>
    private void PresentCredentialCheck(bool saved, Exception? error = null)
    {
        if (_checkCredentialText == null || _configureCredentialsButton == null) return;
        var actions = _configureCredentialsButton.Parent!;
        _updatingChecks = true;
        _checkRows.SuspendLayout();
        actions.SuspendLayout();
        try
        {
            _homeSaved = saved;
            if (_drawerChild is IndependentStartupPage startup) startup.UpdateSaved(_accounts.Selected, saved);
            if (error != null)
            {
                _configureCredentialsButton.Visible = false;
                SetEnvironmentCheck(_checkCredentialIcon, _checkCredentialText, CheckResult.Error,
                    UiText.ReadFailed, FailureDetail.Format(UiText.ReadCredentialError, error));
                return;
            }
            if (!_accountHome) _loginRow.SetEditableValue(saved ? UiText.PasswordSaved : UiText.NoStoredLogin, TextMuted, SelectedCaption);
            _configureCredentialsButton.Visible = !_accountHome && !saved;
            SetEnvironmentCheck(_checkCredentialIcon, _checkCredentialText,
                saved ? CheckResult.Ok : CheckResult.Pending,
                saved ? UiText.SavedLocally : UiText.CredentialsSuggested,
                saved ? UiText.SavedCredentialTip
                      : UiText.NoCredentialTip);
        }
        finally
        {
            actions.ResumeLayout(true);
            _checkRows.ResumeLayout(true);
            _updatingChecks = false;
            if (_checksExpanded) _arrangeLogin?.Invoke();
        }
    }

    /// <summary>
    /// 检查预览实际使用的 ActiveX 和本机 TermService。仅在首页可见时每五秒复查，
    /// 服务查询仅提供诊断，保留 Windows 按需启动服务的机会。
    /// </summary>
    private void RefreshLocalRdpCheck()
    {
        if (_checkRdpText is null || _centerCard?.Visible != true || _keepPreviewRunning) return;
        long now = Environment.TickCount64;
        if (_checkingService || now < _nextRdpCheck) return;
        _nextRdpCheck = now + 5000;

        try
        {
            // PreparePreview 在同一个原生控件上缓存成功配置；句柄重建后由控件重新准备。
            _previewPanel.PreviewControl.PreparePreview();
            _rdpPrepared = true;
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            _rdpPrepared = false;
            SetEnvironmentCheck(_checkRdpIcon, _checkRdpText, CheckResult.Error, UiText.PreviewUnavailable,
                string.Format(UiText.ControlFailed, ex.GetBaseException().Message));
            return;
        }

        _ = ReadServiceStatusAsync();
    }

    /// <summary>服务查询仅作提示。慢查询不占用两个窗口共用的 UI 线程，关窗后不更新提示或日志。</summary>
    private async Task ReadServiceStatusAsync()
    {
        _checkingService = true;
        try
        {
            var status = await Task.Run(static () =>
            {
                using ServiceController service = new("TermService");
                return service.Status;
            });
            if (IsDisposed || Disposing || !IsHandleCreated || _checkRdpText == null) return;
            var (level, text) = status switch
            {
                ServiceControllerStatus.Running => (CheckResult.Ok, UiText.Ready),
                ServiceControllerStatus.Stopped => (CheckResult.Warn, UiText.ServiceStopped),
                ServiceControllerStatus.Paused => (CheckResult.Warn, UiText.ServicePaused),
                ServiceControllerStatus.StartPending => (CheckResult.Pending, UiText.ServiceStarting),
                ServiceControllerStatus.StopPending => (CheckResult.Pending, UiText.ServiceStopping),
                ServiceControllerStatus.PausePending => (CheckResult.Pending, UiText.ServicePausing),
                ServiceControllerStatus.ContinuePending => (CheckResult.Pending, UiText.ServiceResuming),
                _ => (CheckResult.Warn, UiText.ServiceUnknown),
            };
            SetEnvironmentCheck(_checkRdpIcon, _checkRdpText, level, text,
                string.Format(UiText.ServiceSummary, text));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (IsDisposed || Disposing || !IsHandleCreated || _checkRdpText == null) return;
            SetEnvironmentCheck(_checkRdpIcon, _checkRdpText, CheckResult.Error, UiText.ServiceError,
                string.Format(UiText.ServiceReadError, ex.GetBaseException().Message));
        }
        finally { _checkingService = false; }
    }

    /// <summary>
    /// 将简短结果显示在首页，鼠标悬停可查看详情。同一故障持续存在期间只记录一次。
    /// </summary>
    private void SetEnvironmentCheck(Label? icon, Label text, CheckResult level, string result, string detail)
    {
        UpdateCheckItem(icon, text, level, result);
        if (_commandHints.GetToolTip(text) == detail) return;
        _commandHints.SetToolTip(text, detail);
        if (level == CheckResult.Error) AppendLog(string.Format(UiText.Detail, text.AccessibleName, detail), LogLevel.Error);
    }
}
