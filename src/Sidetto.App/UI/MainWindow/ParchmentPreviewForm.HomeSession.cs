// 文件职责：在原生预览与账户详情间切换，保留已经核实的连接；首页不接收远程输入。

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private bool _previewDismissed;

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
            if (!_desktopReady || !_homeLive || _displayAccount != _connectingAccount || _displaySession == null ||
                preview.VerifiedConnectionTarget != _displaySession || !preview.LoginCompleted || preview.DisconnectPending)
                throw new InvalidOperationException(UiText.TargetChanged);
            if (watch && (!_watching || !_watchGuard || !preview.InputBlocked))
                ChangeWatchMode(true, shortcut: false);
            if (!_desktopReady || !_homeLive || watch && (!_watching || !_watchGuard || !preview.InputBlocked)) return;
            SetDrawerOpen(false, animate: false);
            _previewDismissed = false;
            ShowSessionWindow();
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
        if (_previewHost == null || _showingPreview || _previewDismissed) return;
        _showingPreview = true;
        _previewHost.Text = _accountHome ? _rdpCaption : Text;
        _previewHost.Show();
        PositionSettingsDrawer();
        SyncGameMouse();
        if (_watchGuard) FocusWatchSurface();
    }

    /// <summary>登录或解锁时保留 Windows 界面供用户继续，避免失去进入入口或意外断开。</summary>
    internal void CloseSessionView()
    {
        if (!_homeLive && _keepPreviewRunning) _previewHost?.MinimizePreview();
        else HideSessionWindow();
    }

    /// <summary>关掉画面保留已核验的连接。下次轮询不弹回窗口，仍可从账户页进入。</summary>
    private void HideSessionWindow()
    {
        if (_previewHost == null || !_showingPreview) return;
        _previewDismissed = true;
        _showingPreview = false;
        ReleasePreviewInput();
        _gameMouse.Stop();
        _childShortcut.Stop();
        DismissShortcut();
        SetDrawerOpen(false, animate: false);
        _watchSurface.Visible = false;
        _previewHost.ActiveControl = null;
        _previewHost.HideFrame();
        HostConnectionOptions(false);
    }

    /// <summary>只在首次显示桌面或需要 Windows 登录时展示预览，首页保持自己的导航状态。</summary>
    private void SyncHomeSurface(bool showDesktop)
    {
        _homeLive = showDesktop && _desktopReady && _displaySession != null && _accounts.Problem == null &&
            _previewPanel.PreviewControl.VerifiedConnectionTarget == _displaySession && _displayAccount == _connectingAccount;
        _assistantRow.Enabled = _homeLive && AssistantEnabled && !_restricted;
        if (_previewPanel.IsPresentingChildSignIn) _previewDismissed = false;
        if (showDesktop) ShowSessionWindow();
        else { HideSessionWindow(); _previewDismissed = false; }
        if (_watchGuard && _showingPreview) FocusWatchSurface();
        if (_reconnectSurface?.Visible == true) _reconnectSurface.Visible = false;
    }

    private readonly Queue<(string Text, LogLevel Level, Color Color)> _homeLog = [];
    private LogLevel? _logChoice;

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
                if (_logChoice == filter) return;
                _logChoice = filter;
                foreach (var entry in buttons) entry.Link.Mark(entry.Filter == filter);
                _eventLog!.ResetEntries();
                foreach (var item in _homeLog) if (filter == null || item.Level == filter) _eventLog.AppendEntry(item.Text, item.Color);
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
