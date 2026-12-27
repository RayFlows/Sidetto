// 文件职责：把核验和输入状态反映到标题、命令、重连遮罩与画面宿主，不读取 Windows 会话。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    /// <summary>
    /// 用本窗口的 RDP 控件状态更新标题和首页连接行。只有这条连接核验过的子会话编号才显示为已连接目标。
    /// 控件状态读取失败时显示未知，当前子会话的生命周期由首页另一行独立展示。
    /// </summary>
    internal void UpdateHeaderStatus(RdpPreviewConnectionState? state, SessionId? verifiedTarget)
    {
        bool disconnecting = _previewPanel.PreviewControl.DisconnectPending;
        if (state == RdpPreviewConnectionState.Connected && !disconnecting &&
            (verifiedTarget.HasValue || _previewPanel.IsPresentingChildSignIn))
            _awaitingReconnect = false;
        bool failed = _awaitingReconnect && state == RdpPreviewConnectionState.Disconnected && CurrentProgress == null;
        string status = state switch
        {
            RdpPreviewConnectionState.Connected when disconnecting => UiText.Disconnecting,
            RdpPreviewConnectionState.Connected when verifiedTarget is { } target
                => string.Format(UiText.ConnectedSession, target.Value),
            RdpPreviewConnectionState.Connected when _previewPanel.IsPresentingChildSignIn && _childNeedsUnlock
                => _accounts.Separate ? UiText.UnlockPolicyHint : UiText.WaitingUnlock,
            RdpPreviewConnectionState.Connected when _previewPanel.IsPresentingChildSignIn
                => UiText.WaitingSignIn,
            RdpPreviewConnectionState.Connected
                => UiText.VerifyingSession,
            RdpPreviewConnectionState.Connecting
                => UiText.Connecting,
            RdpPreviewConnectionState.Disconnected when failed => UiText.AutoReconnectFailed,
            RdpPreviewConnectionState.Disconnected => UiText.NotConnectedHere,
            _ => UiText.RdpUnknownState,
        };
        if (state != null && CurrentProgress is { } progress && (disconnecting ||
            (!verifiedTarget.HasValue && !_previewPanel.IsPresentingChildSignIn)))
            status = progress.Status;
        UpdateCheckItem(_connectionIcon, _connectionText,
            state switch
            {
                null => CheckResult.Error,
                _ when failed => CheckResult.Error,
                _ when disconnecting => CheckResult.Pending,
                RdpPreviewConnectionState.Connected => verifiedTarget.HasValue ? CheckResult.Ok : CheckResult.Warn,
                _ => CheckResult.Pending,
            }, status);
        string account = _accounts.HasSession && _accounts.Problem == null ? _accounts.Selected.Name + " · " : "";
        PreviewOwner.Text = $"{Program.DisplayName} — {account}{status}";
    }

    /// <summary>在 ActiveX 开始拆除原画面前先绘制进度，避免第一轮状态轮询前露出空白。</summary>
    private void BeginReconnect()
    {
        if (CurrentProgress is not { ReconnectDetail: { } detail } progress) return;
        _pendingWatchRecovery = _connection.Current?.WatchRequested == true || _watchGuard;
        _childShortcut.Stop();
        _gameMouse.Stop();
        SyncWatchMode(false);
        ShowReconnect(progress.Status, detail);
    }

    /// <summary>重连占用原来的预览区，用户仍可打开设置。旧按钮的迟到点击不能断开已经连好的桌面。</summary>
    private void ShowReconnect(string status, string detail)
    {
        _awaitingReconnect = true;
        if (_accountHome)
        {
            _homeLive = false;
            _sessionWindow?.Present(SessionSurface.Reconnecting);
        }
        if (_reconnectSurface == null)
        {
            _reconnectSurface = new(_titleFont, _bodyFont, (sender, e) =>
            {
                if (CurrentProgress?.ReconnectDetail != null) DisconnectPreview(sender, e);
            });
            _workspace!.Controls.Add(_reconnectSurface);
        }
        if (!_reconnectSurface.Visible)
        {
            SetDrawerOpen(false, animate: false);
            if (_previewPanel.ContainsFocus) PreviewOwner.ActiveControl = null;
        }
        PreviewOwner.Text = $"{Program.DisplayName} — {status}";
        _reconnectSurface.Present(status, detail);
    }

    /// <summary>首次连接留在首页。自动重连保留预览区，系统开放登录、解锁或桌面时直接交还画面。</summary>
    internal void SwitchMainView(RdpPreviewConnectionState state) => SwitchMainView(state, CurrentProgress);

    /// <summary>使用同一轮的连接和操作状态更新输入、侧栏命令及可见页面。</summary>
    internal void SwitchMainView(RdpPreviewConnectionState state, PreviewProgress? progress)
    {
        _keepPreviewRunning = state != RdpPreviewConnectionState.Disconnected || progress.HasValue;
        _inputTimer.Enabled = _keepPreviewRunning;
        if (!_keepPreviewRunning) _childShortcut.Stop();
        if (_sessionCommands != null)
            _sessionCommands.Visible = _keepPreviewRunning || _canDisconnect;
        bool reconnecting = progress?.ReconnectDetail != null;
        // 取消重连后，ActiveX 在断开回调前仍可能报告 Connected，旧画面不能再次开放。
        bool showDesktop = state == RdpPreviewConnectionState.Connected && (_previewPanel.PreviewControl.Enabled || _previewPanel.InputHeld) &&
            !_previewPanel.PreviewControl.DisconnectPending;
        SyncWatchMode(showDesktop);
        if (_relativeMouseToggle != null)
            _relativeMouseToggle.Enabled = !_watchGuard &&
                (AccountInputAvailable && state == RdpPreviewConnectionState.Disconnected && !reconnecting ||
                 LiveMouseAvailable && showDesktop && _desktopReady);
        if (!showDesktop) _gameMouse.Stop();

        if (!showDesktop && progress is { ReconnectDetail: { } detail } pending)
        {
            ShowReconnect(pending.Status, detail);
            return;
        }

        if (_accountHome)
        {
            SyncHomeSurface(showDesktop);
            return;
        }
        if (showDesktop && _centerCard?.Visible == true)
        {
            // 先按当前可用空间排好登录画面，再撤下首页，避免露出上次使用的预览尺寸。
            _previewPanel.Dock = DockStyle.Fill;
            _centerCard.Visible = false;
            _previewPanel.BringToFront();
            SetDrawerOpen(false, animate: false);
        }
        else if (!showDesktop && _centerCard?.Visible == false)
        {
            SetDrawerOpen(false, animate: false);
            _centerCard.Visible = true;
            _centerCard.BringToFront();
            _previewPanel.Dock = DockStyle.None;
        }
        if (_reconnectSurface?.Visible == true) _reconnectSurface.Visible = false;
        if (_watchGuard) FocusWatchSurface();
    }

    /// <summary>只有主桌面仍保留子会话时，才在重新连接旁显示注销入口。</summary>
    private void ShowHomeSessionActions(bool retained)
    {
        if (_accountHome) return;
        if (_connectButton != null) _connectButton.Text = retained ? UiText.Reconnect : UiText.Connect;
        _homeSignOut.Visible = retained;
    }

    /// <summary>首页、侧栏和标题栏菜单共用注销校验。首页仅在连接已断开时开放注销。</summary>
    internal void UpdateSessionCommands(bool canDisconnect, bool canLogoff)
    {
        _canDisconnect = canDisconnect;
        _canLogoff = canLogoff;
        _homeSignOut.Enabled = canLogoff && (_accountHome || !canDisconnect);
        if (_disconnectCommand != null) _disconnectCommand.Enabled = canDisconnect;
        if (_logoffCommand != null) _logoffCommand.Enabled = canLogoff;
        if (_credentialSignOut is { IsDisposed: false }) _credentialSignOut.Enabled = canLogoff;
    }
}
