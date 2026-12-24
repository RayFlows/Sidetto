// 文件职责：在原生预览与账户详情间切换，保留已经核实的连接；首页不接收远程输入。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private bool _inDetails;

    /// <summary>先交还键鼠和焦点，再把账户页放到原生预览上方。不中断连接。</summary>
    private void ReturnToDetails(bool general = false)
    {
        if (!_homeLive || !_desktopReady) return;
        SetDrawerOpen(false, animate: false);
        ReleasePreviewInput();
        ActiveControl = null;
        _inDetails = true;
        _watchSurface.Visible = false;
        ShowHomeSurface(true);
        GoHome(general ? HomePage.General : HomePage.Desktop);
        if (!general) _tile.Focus();
    }

    /// <summary>观看和操作都要求同一已核验的会话。切换模式未成功时仍留在账户页。</summary>
    private void ResumeDesktop(bool watch)
    {
        try
        {
            RequireDisplayedAccount();
            if (!_desktopReady || !_homeLive || _displayAccount != _connectingAccount || _displaySession == null ||
                _previewPanel.PreviewControl.VerifiedConnectionTarget != _displaySession) throw new InvalidOperationException(UiText.TargetChanged);
            if (_watching != watch || _watchGuard != watch) ChangeWatchMode(watch, shortcut: false);
            if (_watching != watch || _watchGuard != watch) return;
            _inDetails = false;
            RefreshSessionStatus();
            if (!_showingPreview) return;
            if (_watchGuard) FocusWatchSurface();
            else ReturnFocusAfterDrawer();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.HomeDetails, ex); RefreshSessionStatus(); }
    }

    /// <summary>连接期间保留 RDP 的父窗口和有效尺寸；只改变前后顺序及当前可访问的操作。</summary>
    private void ShowHomeSurface(bool home)
    {
        if (OnHome == home) return;
        SetDrawerOpen(false, animate: false);
        _showingPreview = !home;
        if (home)
        {
            _centerCard!.BringToFront();
            _centerCard.Visible = true;
            if (!_inDetails) _previewPanel.Dock = DockStyle.None;
        }
        else
        {
            GoHome(HomePage.Desktop);
            _previewPanel.Dock = DockStyle.Fill;
            _centerCard!.Visible = false;
            _previewPanel.BringToFront();
        }
        PositionSettingsDrawer();
        Invalidate(new Rectangle(0, 0, ClientSize.Width, Padding.Top));
    }

    /// <summary>首次进入自动显示预览。返回详情后保持页面，直到用户重新进入或 Windows 要求登录。</summary>
    private void SyncHomeSurface(bool showDesktop)
    {
        bool live = showDesktop && _desktopReady && _displaySession != null && _accounts.Problem == null &&
            _previewPanel.PreviewControl.VerifiedConnectionTarget == _displaySession && _displayAccount == _connectingAccount;
        if (!live) _inDetails = false;
        _homeLive = live;
        _detailsButton!.Visible = live && !_inDetails;
        _assistantRow.Enabled = live && AssistantEnabled && !_restricted;
        ShowHomeSurface(!showDesktop || _inDetails);
        if (_watchGuard && _showingPreview) FocusWatchSurface();
        if (_reconnectSurface?.Visible == true) _reconnectSurface.Visible = false;
    }

    private readonly Queue<(string Text, LogLevel Level, Color Color)> _homeLog = [];
    private LogLevel? _logChoice;

    /// <summary>首页单独显示完整活动日志，可筛选、复制或打开原日志目录。</summary>
    private void BuildHomeLog()
    {
        var log = new Panel();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = false, Margin = Padding.Empty };
        DrawerMetrics.Bind(bar, () => bar.Height = bar.LogicalToDeviceUnits(46));
        var buttons = new List<(HomeLink Link, LogLevel? Filter)>();
        foreach (var (title, filter) in new[] { (UiText.HomeLogAll, (LogLevel?)null), (UiText.HomeLogWarn, LogLevel.Warning), (UiText.HomeLogError, LogLevel.Error) })
        {
            var button = new HomeLink(title, _bodyFont, _drawerArrowFont, _labelFont, "", (_, _) =>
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
        var copy = MakePaperCommand(UiText.Copy, (_, _) =>
        {
            if (_eventLog is not { TextLength: > 0 } view) return;
            try { Clipboard.SetText(view.SelectionLength > 0 ? view.SelectedText : view.Text); }
            catch (System.Runtime.InteropServices.ExternalException ex) { ShowError(UiText.Copy, ex); }
        });
        copy.MinimumSize = new Size(78, 34);
        bar.Controls.Add(copy);
        bar.Controls.Add(new ActivityLogInfoButton(_drawerArrowFont, _labelFont, _activityLog.OpenDirectory));
        _eventLog = new ActivityLogView { AccessibleName = UiText.ActivityLog, Font = _bodyFont };
        log.Controls.Add(new PaperTextFrame(_eventLog));
        log.Controls.Add(bar);
        RegisterHomePage(HomePage.Log, log);
    }
}
