/*
 * 文件职责：录入窗口快捷键，只在本机前台窗口或已核验的子会话画面中分派操作。
 * 交互约定：打开已存在的侧栏会保留当前页面与凭据草稿；取消录入不会更改原设置。
 */
using Sidetto.Input;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm : IMessageFilter
{
    private sealed class Shortcut(string name, Func<Keys> read, Func<Keys, bool> save, Action run)
    {
        internal readonly string Name = name;
        internal readonly Func<Keys, bool> Save = save;
        internal readonly Action Run = run;
        internal SettingsActionRow? Row;
        internal Keys Active => read();
    }

    private Shortcut[] _shortcuts = [];
    private Shortcut? _recording;

    /// <summary>在创建窗体句柄前准备三项操作，绑定在本机与子会话里使用相同的顺序。</summary>
    private void InitializeShortcuts()
    {
        _shortcuts =
        [
            new(UiText.OpenAdvanced, () => _previewPreferences.OpenSettingsKey, _previewPreferences.SaveOpenSettingsKey, OpenSettingsFromHotkey),
            new(UiText.ToggleWatch, () => _previewPreferences.WatchModeKey, _previewPreferences.SaveWatchModeKey, ToggleWatchFromHotkey),
            new(UiText.ToggleGameMouse, () => _previewPreferences.GameMouseKey, _previewPreferences.SaveGameMouseKey, ToggleMouseFromHotkey)
        ];
    }

    /// <summary>在快捷键设置页显示每项操作的组合，点击后在本行录入。离开此行立即取消录入。</summary>
    private void AddSettingsHotkey(TableLayoutPanel options)
    {
        SettingsList group = new();
        foreach (var item in _shortcuts)
        {
            item.Row = new SettingsActionRow(item.Name, _bodyFont, (_, _) =>
            {
                item.Row!.Focus();
                _recording = item;
                RefreshHotkeyCaption();
            }) { AccessibleName = item.Name + UiText.ShortcutSuffix };
            item.Row.LostFocus += (_, _) => EndHotkeyRecording();
            group.AddRow(item.Row);
        }
        group.Disposed += ReleaseHotkeyRows;
        RefreshHotkeyCaption();
        options.Controls.Add(group);
    }

    /// <summary>返回总览或收起侧栏时结束录入。子会话状态变化时跳过已释放的行。</summary>
    private void ReleaseHotkeyRows(object? sender, EventArgs e)
    {
        _recording = null;
        foreach (var item in _shortcuts) item.Row = null;
    }

    /// <summary>只处理发给自有前台窗口的按键。观看层会吞掉普通按键，须在控件预处理之前匹配。</summary>
    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        if (message.Msg is not (0x0100 or 0x0104) || !CanInvokeShortcut) return false;
        var item = FindShortcut((Keys)(int)message.WParam | ModifierKeys);
        if (item == null) return false;
        var host = PreviewInputFocus.KeyWindow(message.HWnd);
        if (host == null) return false;
        bool home = _accountHome && host == this;
        if (home)
        {
            // 账户首页只打开自己的通用设置，不改变后台预览的输入模式。
            if (item != _shortcuts[0]) return false;
        }
        else
        {
            if ((host != PreviewOwner && (host != _wing || !_drawerOpen)) ||
                PreviewOwner.Parked || PreviewOwner.WindowState == FormWindowState.Minimized ||
                (_accountHome && !_showingPreview)) return false;
            // 画面内由子会话代理接收。仅未安装代理的独立账户保留原来的本地处理路径。
            if (HasPreviewFocus() && !CanUseLocalPreviewShortcut()) return false;
        }
        // WM_KEYDOWN / WM_SYSKEYDOWN 的第 30 位表示按住连发。
        if ((message.LParam.ToInt64() & (1L << 30)) != 0) return true;
        if (home) OpenHomeSettingsFromHotkey();
        else item.Run();
        return true;
    }

    /// <summary>首页快捷键打开通用设置。编辑账户时保留当前页，避免切页销毁尚未提交的草稿。</summary>
    internal void OpenHomeSettingsFromHotkey()
    {
        if (_drawerChild is InlineCredentialEditor or AccountEditor ||
            _homePage == HomePage.RemoteRdp && _remoteRdp?.HasDraftPassword == true) return;
        GoHome(HomePage.General);
    }

    private bool CanInvokeShortcut => _recording == null && !_modeDialogOpen && !_confirmingClose &&
        !Disposing && !IsDisposed && Enabled;

    /// <summary>只匹配当前启用的组合。消息筛选器无需为每条窗口消息分配委托。</summary>
    private Shortcut? FindShortcut(Keys chord)
    {
        if (chord == Keys.None) return null;
        foreach (var item in _shortcuts)
            if (item.Active == chord) return item;
        return null;
    }

    /// <summary>未安装的副本只处理当前独立账户的已登录画面发给本进程的按键。</summary>
    private bool CanUseLocalPreviewShortcut() =>
        _access.Independent && !_independentAgentInstalled && _desktopReady &&
        _connection.Current is { Active: true, WatchRequested: false, Watching: false } active &&
        _accounts.Access.Independent && _accounts.Selected == _connectingAccount &&
        !_previewPanel.PreviewControl.DisconnectPending && _previewPanel.PreviewControl.VerifiedConnectionTarget == _accounts.Existing &&
        _connection.CanOperate(active.Id, _accounts.Binding);

    /// <summary>显示当前注册或录入状态，避免让失败的快捷键看起来已经可用。</summary>
    private void RefreshHotkeyCaption(string? warning = null)
    {
        foreach (var item in _shortcuts)
        {
            if (item.Row == null) continue;
            bool recording = _recording == item;
            string? error = recording ? warning
                : item.Active != Keys.None && !_childShortcut.Registered.Contains(item.Active) && _childShortcut.Error != null
                    ? UiText.ChildShortcutUnavailable : null;
            var chord = SettingsHotkey.Describe(item.Active);
            string value = error ?? (recording ? UiText.PressShortcut : chord);
            string? detail = recording ? warning : _childShortcut.Error;
            string hint = error == null ? UiText.ShortcutTip : string.Format(UiText.Detail, chord, detail ?? error);
            if (error == null && !recording && _access.Independent && !_independentAgentInstalled)
                hint += "\n" + UiText.IndependentAgentInstall;
            item.Row.SetEditableValue(value, error != null ? StatusErr : PaperFieldSurface.EditableInk, hint);
            _commandHints.SetToolTip(item.Row, hint);
        }
    }

    /// <summary>结束录入并恢复设置行标题，无效的组合不会写入偏好。</summary>
    private void EndHotkeyRecording()
    {
        if (_recording == null) return;
        _recording = null;
        RefreshHotkeyCaption();
    }

    /// <summary>在系统导航键触发默认按钮之前收集组合。仅当用户正在录入时拦截。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        HandleSettingsKey(keyData) || base.ProcessCmdKey(ref msg, keyData);

    /// <summary>内外两种布局共用同一套录入规则。未录入时，账户编辑与返回按钮一致，其余页面收起侧栏。</summary>
    private bool HandleSettingsKey(Keys keyData)
    {
        if (_recording is not { } item)
        {
            if (_accountHome && keyData == Keys.Escape && _homePage != HomePage.Desktop &&
                ActiveControl is not ComboBox { DroppedDown: true }) { BackHome(); return true; }
            if (keyData != Keys.Escape || !_drawerOpen || _resolutionSelector?.DroppedDown == true ||
                _scalingModeSelector?.DroppedDown == true) return false;
            if (_drawerChild is AccountEditor or InlineCredentialEditor) NavigateBack();
            else SetDrawerOpen(false);
            return true;
        }
        if (keyData is Keys.Escape or Keys.Tab or (Keys.Shift | Keys.Tab))
        {
            EndHotkeyRecording();
            return keyData == Keys.Escape;
        }
        Keys key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return true;
        Keys next = keyData == Keys.Delete ? Keys.None : keyData;
        if (next != Keys.None && !SettingsHotkey.IsAllowed(next))
        {
            RefreshHotkeyCaption(UiText.ShortcutFormat);
            return true;
        }
        if (next != Keys.None && _shortcuts.Any(other => other != item && other.Active == next))
        {
            RefreshHotkeyCaption(UiText.DuplicateShortcut);
            return true;
        }
        if (!item.Save(next))
            AppendLog(UiText.ShortcutSaveError, LogLevel.Warning);
        EndHotkeyRecording();
        if (_keepPreviewRunning) SyncPreviewInput();
        return true;
    }

    /// <summary>子会话回调到达时仍须允许操作，弹窗和录入期间不执行旧命令。</summary>
    private void InvokeChildShortcut(Keys key)
    {
        if (CanInvokeShortcut) FindShortcut(key)?.Run();
    }

    /// <summary>在当前预览里打开设置，保留已打开的子页和草稿。</summary>
    private void OpenSettingsFromHotkey()
    {
        if (!_drawerOpen) SetDrawerOpen(true);
        else if (_wing?.Visible == true) _wing.Activate();
        else PreviewOwner.Activate();
    }
}
