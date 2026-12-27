/*
 * 文件职责：把当前会话的观看开关、游戏鼠标和快捷键反馈同步到已核验的 RDP 桌面。
 * 连接边界：只在登录完成后恢复选择，登录和解锁期间保留 Windows 自己的输入。
 * 失败处理：单独记录正在保护的画面和已确认的观看状态，确认失败时保留操作入口供用户恢复。
 * 原生输入窗口与组合键切换方案来自 underwater133 的 SideStage PR #18。
 */
using Sidetto.Input;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly WatchSurface _watchSurface = new();
    private SettingsSwitch? _watchSwitch;
    private ShortcutBanner? _shortcutBanner;
    private bool _desktopReady, _watching, _watchGuard, _modeDialogOpen;
    private bool _clickReminded, _pauseReminded;
    private int _watchGeneration;
    private bool? _retryInput;
    private bool WantsWatch => _connection.Current is { Active: true, WatchRequested: true };
    private bool NextWatchMode => _retryInput ?? !_watchGuard;
    private string? _mouseFeedback;

    /// <summary>当前会话里的第一项。只在实际拦截结果读回后更新开关。</summary>
    private SettingsSwitch CreateWatchSwitch()
    {
        _watchSwitch = new SettingsSwitch(UiText.WatchMode, _bodyFont) { AutoCheck = false, Enabled = false };
        _watchSwitch.Click += (_, _) => ChangeWatchMode(NextWatchMode, shortcut: false);
        _commandHints.SetToolTip(_watchSwitch, UiText.WatchTip);
        return _watchSwitch;
    }

    /// <summary>同一桌面每次登录只自动应用一次。切回 Windows 登录画面时撤销原先的输入限制。</summary>
    private void SyncWatchMode(bool showDesktop)
    {
        var preview = _previewPanel.PreviewControl;
        bool ready = showDesktop && !preview.DisconnectPending && preview.LoginCompleted && preview.VerifiedConnectionTarget.HasValue &&
            !_previewPanel.IsPresentingChildSignIn;
        _watchSwitch!.Enabled = ready;
        if (!ready)
        {
            _retryInput = null;
            _returnFocusPending = false;
            if (_watchGuard && showDesktop && !preview.DisconnectPending && _previewPanel.IsPresentingChildSignIn)
                preview.SetInputBlocked(false);
            if (_desktopReady || _watchGuard)
            {
                _desktopReady = false;
                _mouseFeedback = null;
                _shortcutBanner?.Dismiss();
                UpdateWatchDisplay(false, false);
            }
            return;
        }

        if (_modeDialogOpen || _retryInput.HasValue || (_desktopReady && _watching == WantsWatch &&
            _watching == preview.InputBlocked && _watching == _watchGuard)) return;
        _desktopReady = true;
        if (WantsWatch) ChangeWatchMode(true, shortcut: false);
        else if (preview.InputBlocked || _watchGuard) ChangeWatchMode(false, shortcut: false);
    }

    /// <summary>切换时先释放本机捕获和焦点，再由库确认输入窗口及系统组合键的归属。</summary>
    private void ChangeWatchMode(bool enabled, bool shortcut)
    {
        if (!_desktopReady || _modeDialogOpen || Disposing || IsDisposed) return;
        var preview = _previewPanel.PreviewControl;
        if (preview.DisconnectPending || !preview.LoginCompleted) return;
        if (_connection.Current is not { Active: true } request || !_accounts.Access.Verified ||
            _accounts.Selected.Sid != request.Target.Sid || preview.VerifiedConnectionTarget != _accounts.Existing ||
            request.Target.Child.HasValue && request.Target.Child != _accounts.Existing) return;
        int generation = _watchGeneration;
        bool resumeMouse = _relativeMouseToggle?.Checked == true;
        _mouseFeedback = null;
        _gameMouse.Stop();
        // 先让 ActiveX 收到失焦通知以结束原有的按键和指针操作，再禁用内部输入窗口。
        if (enabled && (preview.ContainsFocus || HasPreviewFocus())) PreviewOwner.ActiveControl = null;
        if (_retryInput.HasValue && !enabled) preview.Enabled = true;
        bool success = preview.SetInputBlocked(enabled) && preview.InputBlocked == enabled;
        // 切换焦点和调用 ActiveX 都可能触发断开回调。旧连接的结果不能更新下一次登录的状态。
        if (generation != _watchGeneration || preview.DisconnectPending || !preview.LoginCompleted ||
            _connection.Current is not { Active: true } active || active.Id != request.Id) return;
        _retryInput = success ? null : enabled;
        _connection.SetWatch(request.Id, success ? enabled : true, confirmed: success);
        UpdateWatchDisplay(success && enabled, !success || enabled);
        if (!success)
        {
            string reason = preview.LastInputBlockFailure ?? UiText.InputUnknown;
            _previewPanel.HoldInput(UiText.ControlUnknown);
            AppendLog(string.Format(UiText.WatchError, reason), LogLevel.Error);
            PostModeDialog(() => PaperDialog.Tell(PreviewOwner.Visible ? PreviewOwner : this, UiText.WatchFailed,
                string.Format(UiText.TryControl, reason), error: true));
            return;
        }

        _previewPanel.ReleaseInputHold();
        AppendLog(enabled ? UiText.WatchStarted : UiText.ControlRestored);
        if (enabled)
        {
            if (resumeMouse && !_pauseReminded && !_previewPreferences.HideMousePauseReminder)
                PostModeDialog(() => ShowWatchReminder(mousePause: true));
            else if (shortcut) ShowShortcutResult(UiText.WatchOn, ShortcutIcon.Watch);
        }
        else
        {
            if (shortcut && resumeMouse) _mouseFeedback = UiText.ControlAndMouse;
            else if (shortcut) ShowShortcutResult(UiText.ControlBack, ShortcutIcon.Control);
            SyncGameMouse();
        }
    }

    /// <summary>只有原生输入状态经过确认后才绘制标题标记。失败时点击开关可重试恢复输入。</summary>
    private void UpdateWatchDisplay(bool watching, bool guard)
    {
        _watchGeneration++;
        _watching = watching;
        _watchGuard = guard;
        _clickReminded = false;
        _watchSwitch!.Checked = watching;
        _watchSwitch.Text = guard && !watching ? UiText.ControlUnknown : UiText.WatchMode;
        if (_relativeMouseToggle != null)
        {
            _relativeMouseToggle.Enabled = LiveMouseAvailable && !guard && _desktopReady;
            SetMouseHints(guard);
        }
        if (guard) FocusWatchSurface();
        else _watchSurface.Visible = false;
        PreviewOwner.Invalidate(new Rectangle(0, 0, PreviewOwner.ClientSize.Width, PreviewOwner.Padding.Top));
    }

    /// <summary>把接收层放在远程画面正上方，保留内侧设置页和收起按钮的层级。</summary>
    private void FocusWatchSurface()
    {
        if (_workspace == null || _watchSurface.Visible || !PreviewOwner.Visible || (!_accountHome && _centerCard?.Visible == true)) return;
        PositionWatchSurface();
        _watchSurface.PlaceAbove(_previewPanel);
        _watchSurface.Visible = true;
        if (!_drawerOpen && PreviewOwner.ContainsFocus) _watchSurface.Focus();
    }

    /// <summary>按实际可见的 RDP 区域裁切，在一比一模式滚动画面时跟随视口。</summary>
    public void PositionWatchSurface()
    {
        if (!_watchGuard || _workspace == null || !_workspace.IsHandleCreated || Disposing || IsDisposed) return;
        Rectangle visible = PreviewMouseCapture.VisibleBounds(_previewPanel.PreviewControl);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        _watchSurface.Bounds = _workspace.RectangleToClient(visible);
    }

    /// <summary>等误触的鼠标按键抬起再提示，避免按下过程跨过模态窗口。</summary>
    private void WatchSurfaceClicked(object? sender, MouseEventArgs args)
    {
        if (!_watching || _clickReminded || _previewPreferences.HideWatchClickReminder) return;
        _clickReminded = true;
        PostModeDialog(() => ShowWatchReminder(mousePause: false));
    }

    /// <summary>离开本轮状态更新后再进入模态循环，忽略来自旧连接或上一次切换的弹窗。</summary>
    private void PostModeDialog(Action show)
    {
        int generation = _watchGeneration;
        BeginInvoke(() =>
        {
            if (IsDisposed || Disposing || _modeDialogOpen || !Enabled || generation != _watchGeneration ||
                _previewPanel.PreviewControl.DisconnectPending) return;
            _modeDialogOpen = true;
            _shortcutBanner?.Dismiss();
            try { show(); }
            finally { _modeDialogOpen = false; }
        });
    }

    /// <summary>首次暂停游戏鼠标和首次误触分别记忆选择。恢复操作只对刚才看到的连接生效。</summary>
    private void ShowWatchReminder(bool mousePause)
    {
        if (mousePause) _pauseReminded = true;
        int generation = _watchGeneration;
        var chord = _shortcuts[1].Active;
        string way = chord == Keys.None ? UiText.WatchExit :
            string.Format(UiText.WatchExitShortcut, SettingsHotkey.Describe(chord));
        using var dialog = new PaperDialog(Program.DisplayName, mousePause ? UiText.MousePaused : UiText.Watching,
            mousePause ? UiText.MousePauseHint :
            string.Format(UiText.WatchExplanation, way));
        var remember = new CheckBox { Text = UiText.DontAsk, AutoSize = true, FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand, Margin = new Padding(0, 16, 0, 0) };
        dialog.AddOptions(remember);
        if (!mousePause) dialog.AddAction(UiText.TakeControl, DialogResult.Yes, accent: true);
        var dismiss = dialog.AddAction(UiText.GotIt, DialogResult.Cancel, accent: mousePause);
        dialog.AcceptButton = dialog.CancelButton = dismiss;
        dialog.ActiveControl = dismiss;
        bool resume = dialog.ShowDialog(PreviewOwner.Visible ? PreviewOwner : this) == DialogResult.Yes;
        if (remember.Checked && !_previewPreferences.SuppressReminder(mousePause))
            AppendLog(UiText.ReminderSaveError, LogLevel.Warning);
        if (resume && IsHandleCreated && _connection.Current is { } original) BeginInvoke(() =>
        {
            if (generation != _watchGeneration || !_watching || !_accounts.Access.Verified ||
                !_connection.CanOperate(original.Id, _accounts.Binding)) return;
            try
            {
                RequireDisplayedAccount();
                if (_connection.CanOperate(original.Id, _accounts.Binding)) ChangeWatchMode(false, shortcut: false);
            }
            catch (Exception ex) when (IsDisplayable(ex)) { AppendLog(ex.Message, LogLevel.Warning); }
        });
    }

    /// <summary>仅在可操作的子会话中响应快捷键，避免未连接时意外改变下次登录偏好。</summary>
    private void ToggleWatchFromHotkey()
    {
        if (_desktopReady) ChangeWatchMode(NextWatchMode, shortcut: true);
        else ShowShortcutResult(UiText.SignInFirst, ShortcutIcon.Warning);
    }

    /// <summary>游戏鼠标成功开启的反馈由握手回调发送。观看时不会改写暂停前的选择。</summary>
    private void ToggleMouseFromHotkey()
    {
        if (_access.Independent && !LiveMouseAvailable && _desktopReady && !_watchGuard)
        {
            ShowShortcutResult(UiText.IndependentMouseInstall, ShortcutIcon.Warning);
            return;
        }
        if (!LiveMouseAvailable || !_desktopReady || _watchGuard || _relativeMouseToggle == null)
        {
            ShowShortcutResult(_watchGuard ? UiText.ExitWatchFirst : UiText.SignInFirst, ShortcutIcon.Warning);
            return;
        }
        bool enable = !_relativeMouseToggle.Checked;
        _mouseFeedback = enable ? UiText.MouseOn : null;
        _relativeMouseToggle.Checked = enable;
        if (!enable) ShowShortcutResult(UiText.MouseOff, ShortcutIcon.MouseOff);
    }

    /// <summary>预览隐藏后不保留浮在其他窗口上方的反馈。</summary>
    public void DismissShortcut() => _shortcutBanner?.Dismiss();

    /// <summary>两种切换共用同一条提示。后台保留连接时保持原窗口位置与前台输入焦点。</summary>
    private void ShowShortcutResult(string text, ShortcutIcon icon)
    {
        if (_workspace == null || !_workspace.Visible || PreviewOwner.Parked ||
            PreviewOwner.WindowState == FormWindowState.Minimized || Disposing || IsDisposed) return;
        try
        {
            _shortcutBanner ??= new ShortcutBanner(_workspace);
            _shortcutBanner.ShowResult(text, icon);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            _shortcutBanner?.Dispose();
            _shortcutBanner = null;
            AppendLog(string.Format(UiText.ShortcutNoticeError, error.Message), LogLevel.Warning);
        }
    }
}
