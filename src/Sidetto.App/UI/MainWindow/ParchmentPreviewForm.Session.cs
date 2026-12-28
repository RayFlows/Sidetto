// 文件职责：把会话快照、请求状态和窗口命令接到同一轮目标核验。只在 UI 线程调用 RDP 控件。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly DesktopResolutionCheck _resolutionCheck;

    /// <summary>主桌面账户、独立账户和观看模式都只核对已登录、已解锁且归属一致的本次连接。</summary>
    private RemoteDesktopDisplay? VerifiedDisplay(SessionId child) =>
        _desktopReady && _accounts.Access.Verified && _connection.Current is { } request &&
        request.Target.Child == child && _connection.CanOperate(request.Id, _accounts.Binding)
            ? _previewPanel.PreviewControl.DisplayFor(child) : null;

    /// <summary>取消自动重连，只断开预览，保留子会话和其中的程序。</summary>
    private void DisconnectPreview(object? sender, EventArgs e)
    {
        if (!_canDisconnect) return;
        try { RequestDisconnect(); }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.RdpDisconnectError, ex); }
        RefreshSessionNow();
    }

    /// <summary>关闭键、侧栏和首页走同一个断开入口。原生控件拒绝或已换连接时，不视为本次成功。</summary>
    private bool RequestDisconnect()
    {
        if (!_canDisconnect) return false;
        _monitor.Invalidate();
        _awaitingReconnect = false;
        var preview = _previewPanel.PreviewControl;
        // 取消交接时只执行用户的断开请求，不重复结束 UU 刚启动的新串流。
        SessionId? restore = CurrentProgress == null && preview.LoginCompleted ? preview.VerifiedConnectionTarget : null;
        CancelRemoteControl();
        _recovery.Cancel();
        if (preview.GetConnectionState() != RdpPreviewConnectionState.Disconnected) AppendLog(UiText.RequestDisconnect);
        if (!_coordinator.Disconnect()) return false;
        _pendingWatchRecovery = false;
        RestoreAfterDisconnect(restore);
        return true;
    }

    /// <summary>核对目标并取得用户确认后才请求 Windows 注销子会话。</summary>
    private void LogoffChildSession(object? sender, EventArgs e)
    {
        if (!_canLogoff) return;
        try
        {
            var child = _sessionInspector.TryGetChildSession();
            if (child is not { IsChildSession: true, StateQueryError: null } ||
                child.Id == _sessionInspector.GetCurrentSession().Id) return;
            if (_previewPanel.PreviewControl.GetConnectionState() != RdpPreviewConnectionState.Disconnected &&
                _previewPanel.PreviewControl.VerifiedConnectionTarget != child.Id)
                throw new InvalidOperationException(UiText.TargetChanged);
            RequireDisplayedAccount();
            var account = _accounts.Selected;
            _accounts.Require(account, child.Id);
            using var dialog = new PaperDialog(Program.DisplayName, string.Format(UiText.SignOutId, child.Id.Value),
                string.Format(UiText.AccountSignOut, account.Name));
            dialog.AddConfirmation(UiText.SignOutChild);
            if (_showAccountDialog(dialog) != DialogResult.OK) return;
            RequestSignOut(account, child.Id);
            NavigateBack();
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.SignOutError, ex);
        }
        RefreshSessionNow();
    }

    /// <summary>注销前由协调器重新核实账户与会话。连接窗口的操作不改变首页所在页面。</summary>
    private void RequestSignOut(LoginAccount account, SessionId id)
    {
        _awaitingReconnect = false;
        CancelRemoteControl();
        _recovery.Cancel();
        SignOutVerified(account, id);
        AppendLog(string.Format(UiText.SignOutAccepted, id.Value), LogLevel.Warning);
    }

    /// <summary>定期读取会话状态，避免把传输层连接误认为已登录。</summary>
    private void ConfigureRefreshTimer()
    {
        _refreshTimer.Interval = 500;
        _refreshTimer.Tick += PollSession;
        _refreshTimer.Start();
    }

    private LatestRead<SessionObservation> _monitor => _coordinator.Monitor;

    /// <summary>运行中的主动刷新和定时器走同一后台队列。首轮创建控件及离屏宿主仍同步初始化。</summary>
    private void RefreshSessionStatus()
    {
        if (_watchSessionChanges && IsHandleCreated)
        {
            _ = ReadSessionAsync(refresh: true);
            return;
        }
        RefreshSessionNow();
    }

    /// <summary>返回编辑页或提交原生命令后，立即更新目标与操作入口，不能等下一次后台回写。</summary>
    private void RefreshSessionNow()
    {
        _monitor.Invalidate();
        PresentSession(null);
    }

    /// <summary>计时器不堆积慢查询。注入的离屏观察器不接触系统服务。</summary>
    private void PollSession(object? sender, EventArgs e)
    {
        if (_watchSessionChanges) _ = ReadSessionAsync(refresh: false);
        else RefreshSessionStatus();
    }

    /// <summary>后台不访问 ActiveX、窗口状态或凭据。原生通知和用户命令都可让在途结果失效。</summary>
    private async Task ReadSessionAsync(bool refresh)
    {
        if (_refreshInProgress || _confirmingClose || !IsHandleCreated || IsDisposed || Disposing) return;
        try
        {
            var next = await _monitor.ReadAsync(() => _accounts.Inspect(_sessionInspector), refresh);
            if (next != null && IsHandleCreated && !IsDisposed && !Disposing) PresentSession(next);
        }
        catch (Exception ex) when (IsDisplayable(ex) || ex is DllNotFoundException or EntryPointNotFoundException)
        {
            if (!IsDisposed && !Disposing) PresentSession(null, ex);
        }
    }

    /// <summary>对同一轮观察结果做界面呈现，失败时立即撤销操作能力。</summary>
    private void PresentSession(SessionObservation? observation, Exception? failure = null)
    {
        if (_refreshInProgress || _confirmingClose || IsDisposed) return;
        _refreshInProgress = true;
        bool? capability = null;
        RdpPreviewConnectionState? observedConnection = null;
        bool childWasRead = false;
        long? observedRequest = _connection.Current?.Id;
        try
        {
            // 先取得本窗口的连接状态。即使随后 Windows 拒绝查询子会话，也能展示这个结果。
            RdpPreviewConnectionState prev = _rdpPrepared ? _previewPanel.PreviewControl.GetConnectionState()
                : RdpPreviewConnectionState.Disconnected;
            observedConnection = prev;
            RefreshLocalRdpCheck();
            if (failure != null) throw new InvalidOperationException(failure.Message, failure);
            bool enabled = observation?.Enabled ?? _sessionInspector.IsChildSessionsEnabled();
            capability = enabled;
            UpdateCapabilityCheck(enabled);
            SessionSnapshot parent = observation?.Parent ?? _sessionInspector.GetCurrentSession();
            SessionSnapshot? child = observation != null ? observation.Child : _sessionInspector.TryGetChildSession();
            childWasRead = true;
            if (observation == null) _accounts.Refresh(parent, child);
            else _accounts.Apply(observation.Accounts);
            bool disconnected = prev == RdpPreviewConnectionState.Disconnected;
            if (disconnected && !_remoteControl.Active) _singleUseLogin = false;
            if (!disconnected && child is { IsDesktopReady: true })
                _coordinator.RequireChild(child.Id);
            ShowHomeSessionActions(_accounts.Existing.HasValue);
            PresentAccount();
            string windowsStatus = SessionStatus.Summary(enabled, parent, child);
            if (_lastWindowsSessionStatus != windowsStatus)
            {
                AppendLog(windowsStatus, parent.StateQueryError.HasValue || child?.StateQueryError != null
                    ? LogLevel.Warning : LogLevel.Info);
                _lastWindowsSessionStatus = windowsStatus;
            }
            UpdateCheckItem(_childSessionIcon, _childSessionText,
                child is null ? CheckResult.Pending : child.IsDesktopReady ? CheckResult.Ok : CheckResult.Warn,
                child is null ? UiText.NoChildSession : SessionStatus.Describe(child));
            _childNeedsUnlock              = child?.IsLocked == true;

            // 环境检查指示
            UpdateCheckItem(_checkParentIcon, _checkParentText,
                parent.IsDesktopReady && parent.StateQueryError is null ? CheckResult.Ok : CheckResult.Warn,
                SessionStatus.Describe(parent));

            (SessionId? verifiedTarget, string? verificationMessage) = prev == RdpPreviewConnectionState.Connected
                ? _coordinator.VerifyDesktop(_desktopReady ? observation : null) : (null, null);
            if (_connection.Current?.Id != observedRequest) return;
            if (verifiedTarget.HasValue)
            {
                string msg = string.Format(UiText.TargetVerified, verifiedTarget.Value);
                if (_lastVerifiedChild != msg) AppendLog(msg);
                _lastVerifiedChild = msg;
                _lastTransientStatus = string.Empty;
            }
            else if (verificationMessage != null)
            {
                AppendTransientStatus(_previewPanel.IsPresentingChildSignIn
                    ? (_childNeedsUnlock ? UiText.UnlockRemote : UiText.WaitingForWindows)
                    : verificationMessage);
            }
            else _lastVerifiedChild = _lastTransientStatus = string.Empty;

            bool verified = verifiedTarget.HasValue;
            ObserveRemoteControl(parent, verifiedTarget);
            SyncAssistant(child, verifiedTarget);
            if (!_accountHome && _connectButton != null)
                _connectButton.Enabled = _accounts.Problem == null && ConnectionEnvironmentReady && disconnected && !_remoteControl.Active;
            UpdateSettingsAvailability(prev);
            if (_registeredForSessions && ParentRecoveryEnabled)
                _recovery.Observe(parent, verifiedTarget);

            // 告知面板当前状态，让它控制 AxHost 可用性和空状态遮罩
            if (verified && (_retryInput.HasValue || WantsWatch && !_previewPanel.PreviewControl.InputBlocked))
                _previewPanel.HoldInput(_retryInput.HasValue ? UiText.ControlUnknown : UiText.WatchMode);
            _previewPanel.SetPreviewState(
                prev,
                hasChildSession:        child is not null,
                childSessionsEnabled:   enabled,
                isVerifiedChildSession: verified,
                verificationMessage:    verificationMessage);

            _sharing.Observe(disconnected);
            if (_muteAudioToggle != null) _muteAudioToggle.Enabled = !_remoteControl.Active && (disconnected || verified);

            UpdateHeaderStatus(prev, verifiedTarget);
            bool targetMatches = disconnected || _previewPanel.PreviewControl.VerifiedConnectionTarget == child?.Id;
            UpdateSessionCommands(!disconnected || _remoteControl.Active,
                _accounts.Problem == null && !_remoteControl.Active && targetMatches && child is { IsChildSession: true, StateQueryError: null } && child.Id != parent.Id);
            SwitchMainView(prev);
            _coordinator.Observe(observedRequest, child, verified && _desktopReady, _watching && _watchGuard);
            if (verifiedTarget is { } target && _connection.Current?.Id == observedRequest)
                _resolutionCheck.Observe(target);
            // 首次登录的请求在 Observe 中才绑定实际会话号，随后才能为该请求启动鼠标代理。
            if (!disconnected) SyncGameMouse();
            if (_connection.Current is { Active: false } && !_awaitingReconnect) _pendingWatchRecovery = false;
            TryPresentStartupUpdate();
            _lastPollError = null;
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException or System.ComponentModel.Win32Exception
                                      or InvalidOperationException
                                      or InvalidDataException
                                      or System.Runtime.InteropServices.COMException
                                      or DllNotFoundException
                                      or EntryPointNotFoundException
                                      or UnauthorizedAccessException
                                      or ArgumentException)
        {
            // 瞬态或平台失败：显示给用户但不崩溃刷新循环
            _recovery.ClearTarget();
            if (_connection.Current is { Active: true } pending && pending.Id == observedRequest)
                _connection.Observe(pending.Id, pending.Target, false, null, false);
            ApplyAccountBoundary(default);
            _accountNotice.Text = UiText.OwnerMismatch;
            _accountNotice.Visible = true;
            _displayAccount = null;
            if (_drawerChild is InlineCredentialEditor or AccountEditor) LeaveDrawerPage();
            if (_loginRow != null) _loginRow.Enabled = false;
            if (_credentialsRow != null) _credentialsRow.Enabled = false;
            if (_lastPollError != ex.Message) AppendLog(string.Format(UiText.SessionReadError, ex.Message), LogLevel.Error);
            _lastPollError = ex.Message;
            if (capability is null) UpdateCapabilityCheck(null);
            UpdateCheckItem(_checkParentIcon, _checkParentText, CheckResult.Error, UiText.NotConfirmed);
            if (!childWasRead)
            {
                UpdateCheckItem(_childSessionIcon, _childSessionText, CheckResult.Error, UiText.CannotConfirm);
                ShowHomeSessionActions(false);
            }
            _previewPanel.SetPreviewUnavailable(string.Format(UiText.WindowsStatusError, ex.Message));
            SwitchMainView(RdpPreviewConnectionState.Disconnected);
            UpdateHeaderStatus(observedConnection, null);
            if (_connectButton   != null) _connectButton.Enabled   = false;
            UpdateSessionCommands(observedConnection is RdpPreviewConnectionState.Connected or RdpPreviewConnectionState.Connecting || CurrentProgress?.ReconnectDetail != null, false);
            if (_muteAudioToggle != null) _muteAudioToggle.Enabled = false;
        }
        finally { _refreshInProgress = false; UpdateChecks(); RefreshHome(); }
    }

}
