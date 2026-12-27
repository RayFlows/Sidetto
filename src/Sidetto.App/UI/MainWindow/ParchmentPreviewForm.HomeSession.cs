// 文件职责：在原生预览与账户详情间切换，保留已经核实的连接；首页不接收远程输入。

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly SessionWindowPresenter? _sessionWindow;
    private bool _showingPreview => _sessionWindow?.Showing == true;

    /// <summary>在独立的首页定位设置，不改变已经连接的画面和输入模式。</summary>
    private void OpenHomeSettings(HomePage page)
    {
        SetDrawerOpen(false, animate: false);
        RestoreFrame();
        Activate();
        GoHome(page);
        if (page == HomePage.Display) _tabs[page].Focus();
        else _generalLink.Focus();
    }

    /// <summary>进入观看需先确认隔离；从观看恢复操作则要先显示宿主，让原生输入窗口可以接收焦点。</summary>
    private void ResumeDesktop(bool watch)
    {
        try
        {
            RequireDisplayedAccount();
            var preview = _previewPanel.PreviewControl;
            if (_connection.Current is not { } request || !_connection.CanOperate(request.Id, _accounts.Binding) ||
                !_desktopReady || !_homeLive || _displayAccount != _connectingAccount || _displaySession == null ||
                preview.VerifiedConnectionTarget != _displaySession || !preview.LoginCompleted || preview.DisconnectPending)
                throw new InvalidOperationException(UiText.TargetChanged);
            if (watch && (!_watching || !_watchGuard || !preview.InputBlocked))
                ChangeWatchMode(true, shortcut: false);
            if (!_desktopReady || !_homeLive || watch && (!_watching || !_watchGuard || !preview.InputBlocked)) return;
            SetDrawerOpen(false, animate: false);
            _sessionWindow?.Resume();
            PreviewOwner.RestoreFrame();
            PreviewOwner.Activate();
            if (watch) { FocusWatchSurface(); _watchSurface.Focus(); }
            else
            {
                if (_watchGuard || _watching || preview.InputBlocked) ChangeWatchMode(false, shortcut: false);
                if (!_watchGuard && !_watching && !preview.InputBlocked && _desktopReady) ReturnFocusAfterDrawer();
            }
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.HomeDetails, ex); RefreshSessionStatus(); }
    }

    /// <summary>整条连接只显示一个原生宿主。轮询时不激活或还原用户已最小化的窗口。</summary>
    private void ShowSessionWindow()
    {
        if (_previewHost == null) return;
        _previewHost.Show();
        PositionSettingsDrawer();
        SyncGameMouse();
        if (_watchGuard) FocusWatchSurface();
    }

    /// <summary>只处理用户关闭连接窗口的意图，首页退出和更新不会经过这里。</summary>
    public void CloseSessionView()
    {
        if (_previewHost == null || !_showingPreview || _confirmingClose || _preparingUpdate || _exitingForUpdate) return;
        _confirmingClose = true;
        _monitor.Invalidate();
        try
        {
            ReleasePreviewInput();
            SessionWindowClose.Run(_previewPreferences.OnSessionWindowClose, ReadWindowTarget, AskWindowAction,
                canHide =>
                {
                    if (canHide) _sessionWindow!.Dismiss();
                    else _previewHost.MinimizePreview();
                }, RequestDisconnect, (account, id) =>
                {
                    // 模态框内轮询已暂停；即使记住了注销，也不能在桌面已锁定或换连接后直接提交。
                    var request = _connection.Current;
                    var child = _previewPanel.PreviewControl.VerifyConnectedChildSession();
                    if (child.Id != id || child.IsLocked != false || request != _connection.Current ||
                        !ReadWindowTarget().CanSignOut) throw new InvalidOperationException(UiText.CloseStateChanged);
                    RequestSignOut(account, id);
                }, RememberSessionClose);
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.CloseFailed, ex); }
        finally
        {
            _confirmingClose = false;
            if (!IsDisposed && !Disposing && _watchSessionChanges) RefreshSessionStatus();
        }
    }

    /// <summary>关闭意图绑定请求编号和已登录的原生目标。注销时还需由协调器实时核对 Windows 归属。</summary>
    private SessionWindowTarget ReadWindowTarget()
    {
        var preview = _previewPanel.PreviewControl;
        var request = _connection.Current;
        bool ready = _homeLive && _desktopReady && request != null && _accounts.Access.Verified &&
            _connection.CanOperate(request.Id, _accounts.Binding) && _connectingAccount == _displayAccount &&
            _displayAccount == _accounts.Selected && _displaySession == request.Target.Child &&
            preview.VerifiedConnectionTarget == _displaySession && preview.LoginCompleted && !preview.DisconnectPending;
        return new(request?.Id, _displayAccount, new(request?.Active == true, _displaySession, ready && _canLogoff),
            _canDisconnect && !preview.DisconnectPending, ready);
    }

    /// <summary>从弹窗读取本次操作；只有操作成功后才可能保存。</summary>
    private SessionWindowChoice AskWindowAction(SessionWindowTarget target)
    {
        using var dialog = new SessionWindowDialog(target);
        return dialog.Choice(_showAccountDialog(dialog));
    }

    /// <summary>关掉画面保留已核验的连接。下次轮询不弹回窗口，仍可从账户页进入。</summary>
    private void HideSessionWindow()
    {
        if (_previewHost == null) return;
        ReleasePreviewInput();
        _gameMouse.Stop();
        _childShortcut.Stop();
        DismissShortcut();
        SetDrawerOpen(false, animate: false);
        _watchSurface.Visible = false;
        _previewHost.ActiveControl = null;
        _previewHost.HideFrame();
    }

    /// <summary>只在首次显示桌面或需要 Windows 登录时展示预览，首页保持自己的导航状态。</summary>
    private void SyncHomeSurface(bool showDesktop)
    {
        _homeLive = showDesktop && _desktopReady && _displaySession != null && _accounts.Problem == null &&
            _previewPanel.PreviewControl.VerifiedConnectionTarget == _displaySession && _displayAccount == _connectingAccount;
        _assistantRow.Enabled = _homeLive && AssistantEnabled;
        _sessionWindow?.Present(showDesktop
            ? _previewPanel.IsPresentingChildSignIn ? SessionSurface.SignIn : SessionSurface.Desktop
            : _connection.Current?.Active == true ? SessionSurface.Waiting : SessionSurface.Idle);
        if (_watchGuard && _showingPreview) FocusWatchSurface();
        if (_reconnectSurface?.Visible == true) _reconnectSurface.Visible = false;
    }

    /// <summary>首页单独显示完整活动日志，可筛选或打开原日志目录。</summary>
    private void BuildHomeLog()
    {
        var log = new Panel();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = false, Margin = Padding.Empty };
        DrawerMetrics.Bind(bar, () => bar.Height = bar.LogicalToDeviceUnits(46));
        var buttons = new List<(HomeLink Link, LogLevel? Filter)>();
        foreach (var (title, filter) in new[] { (UiText.HomeLogAll, (LogLevel?)null), (UiText.HomeLogWarn, LogLevel.Warning), (UiText.HomeLogError, LogLevel.Error) })
        {
            var button = new HomeLink(title, _bodyFont, _drawerArrowFont, _labelFont, HomeIcon.None, (_, _) =>
            {
                if (!_eventLog!.SetFilter(filter)) return;
                foreach (var entry in buttons) entry.Link.Mark(entry.Filter == filter);
            }, HomeLink.Style.Section);
            button.Mark(filter == null);
            buttons.Add((button, filter));
            DrawerMetrics.Bind(button, () => button.Size = new(TextRenderer.MeasureText(title, button.Font).Width + button.LogicalToDeviceUnits(22), button.LogicalToDeviceUnits(34)));
            bar.Controls.Add(button);
        }
        bar.Controls.Add(new ActivityLogInfoButton(_drawerArrowFont, _labelFont, _activityLog.OpenDirectory));
        _eventLog = new ActivityLogView { AccessibleName = UiText.ActivityLog, Font = _bodyFont };
        log.Controls.Add(new PaperTextFrame(_eventLog));
        log.Controls.Add(bar);
        RegisterHomePage(HomePage.Log, log);
    }
}
