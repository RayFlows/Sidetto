/*
 * 文件职责：在侧栏录入全局快捷键，统一分派本机和子会话触发的设置、观看和游戏鼠标操作。
 * 交互约定：打开已存在的侧栏会保留当前页面与凭据草稿；取消录入不会更改原设置。
 */
using Sidetto.Input;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm : IMessageFilter
{
    private sealed class Shortcut(int index, string name, Func<Keys> read, Func<Keys, bool> save, Action run)
    {
        internal readonly SettingsHotkey Registration = new(index);
        internal readonly string Name = name;
        internal readonly Func<Keys> Read = read;
        internal readonly Func<Keys, bool> Save = save;
        internal readonly Action Run = run;
        internal SettingsActionRow? Row;
        internal bool Unavailable;
        internal Keys Active => Unavailable ? Keys.None : Read();
    }

    private Shortcut[] _shortcuts = [];
    private Shortcut? _recording;

    /// <summary>在创建窗体句柄前准备三项操作，绑定在本机与子会话里使用相同的顺序。</summary>
    private void InitializeShortcuts()
    {
        _shortcuts =
        [
            new(0, UiText.OpenAdvanced, () => _previewPreferences.OpenSettingsKey, _previewPreferences.SaveOpenSettingsKey, OpenSettingsFromHotkey),
            new(1, UiText.ToggleWatch, () => _previewPreferences.WatchModeKey, _previewPreferences.SaveWatchModeKey, ToggleWatchFromHotkey),
            new(2, UiText.ToggleGameMouse, () => _previewPreferences.GameMouseKey, _previewPreferences.SaveGameMouseKey, ToggleMouseFromHotkey)
        ];
    }

    /// <summary>在全局快捷键设置页显示每项操作的组合，点击后在本行录入。离开此行立即取消录入。</summary>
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

    /// <summary>返回总览或收起侧栏时结束录入。全局注册继续生效，子会话状态变化时跳过已释放的行。</summary>
    private void ReleaseHotkeyRows(object? sender, EventArgs e)
    {
        _recording = null;
        foreach (var item in _shortcuts) item.Row = null;
    }

    /// <summary>每次创建窗口句柄时重新注册。发生冲突时保留用户偏好，并允许在设置中改键。</summary>
    private void RegisterSettingsHotkey()
    {
        if (_accountHome) Application.AddMessageFilter(this);
        foreach (var item in _shortcuts)
        {
            item.Unavailable = !item.Registration.TryBind(Handle, item.Read());
            if (item.Unavailable) AppendLog(string.Format(UiText.ChangeShortcut, item.Name), LogLevel.Warning);
        }
        RefreshHotkeyCaption();
    }

    /// <summary>未安装的副本保留本进程能收到的组合。安装版和主桌面账户共用子会话订阅，避免重复触发。</summary>
    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        if (message.Msg is not (0x0100 or 0x0104) || !_access.Independent || _independentAgentInstalled || !_desktopReady ||
            _recording != null || _modeDialogOpen || !HasPreviewFocus() ||
            _connection.Current is not { Active: true, WatchRequested: false, Watching: false } active ||
            !_accounts.Access.Independent || _accounts.Selected != _connectingAccount ||
            _previewPanel.PreviewControl.DisconnectPending || _previewPanel.PreviewControl.VerifiedConnectionTarget != _accounts.Existing ||
            !_connection.CanOperate(active.Id, _accounts.Binding)) return false;
        Keys chord = (Keys)(int)message.WParam | ModifierKeys;
        var item = _shortcuts.FirstOrDefault(entry => entry.Active != Keys.None && entry.Active == chord);
        if (item == null) return false;
        // WM_KEYDOWN / WM_SYSKEYDOWN 第 30 位表示按住连发。与全局热键的 MOD_NOREPEAT 一致。
        if ((message.LParam.ToInt64() & (1L << 30)) == 0) InvokeShortcut(item);
        return true;
    }

    /// <summary>显示当前注册或录入状态，避免让失败的快捷键看起来已经可用。</summary>
    private void RefreshHotkeyCaption(string? warning = null)
    {
        foreach (var item in _shortcuts)
        {
            if (item.Row == null) continue;
            bool recording = _recording == item;
            string? error = recording ? warning : item.Unavailable ? UiText.ShortcutTaken
                : item.Active != Keys.None && !_childShortcut.Registered.Contains(item.Active) && _childShortcut.Error != null
                    ? UiText.ChildShortcutUnavailable : null;
            var chord = SettingsHotkey.Describe(item.Read());
            string value = error ?? (recording ? UiText.PressShortcut : chord);
            string? detail = recording ? warning : item.Unavailable ? UiText.ShortcutTakenHint : _childShortcut.Error;
            string hint = error == null ? UiText.ShortcutTip : string.Format(UiText.Detail, chord, detail ?? error);
            if (error == null && !recording && _access.Independent && !_independentAgentInstalled)
                hint += "\n" + UiText.IndependentAgentInstall;
            item.Row.SetEditableValue(value, error != null ? StatusErr : PaperFieldSurface.EditableInk, hint);
            _commandHints.SetToolTip(item.Row, hint);
        }
    }

    /// <summary>结束录入并恢复设置行标题，未被系统接受的组合不会写入偏好。</summary>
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
        if (next != Keys.None && _shortcuts.Any(other => other != item && other.Read() == next))
        {
            RefreshHotkeyCaption(UiText.DuplicateShortcut);
            return true;
        }
        if (!item.Registration.TryBind(Handle, next))
        {
            RefreshHotkeyCaption(UiText.InvalidShortcut);
            return true;
        }
        item.Unavailable = false;
        if (!item.Save(next))
            AppendLog(UiText.ShortcutSaveError, LogLevel.Warning);
        EndHotkeyRecording();
        if (_keepPreviewRunning) SyncPreviewInput();
        return true;
    }

    /// <summary>录入时拦住已注册组合，弹窗期间保留当前模式，避免热键抢走确认框焦点。</summary>
    private void InvokeShortcut(Shortcut? item)
    {
        if (item == null || !Enabled || Disposing || IsDisposed || _confirmingClose || _modeDialogOpen) return;
        if (_recording == null) item.Run();
        else if (_recording == item) EndHotkeyRecording();
        else RefreshHotkeyCaption(UiText.DuplicateShortcut);
    }

    /// <summary>从普通最小化或已连接的后台预览唤回原窗口。模态确认期间不抢占对话框。</summary>
    private void OpenSettingsFromHotkey()
    {
        if (!Enabled || Disposing || IsDisposed || _confirmingClose) return;
        if (_accountHome && !_showingPreview) { RestoreFrame(); Activate(); GoHome(HomePage.General); return; }
        PreviewOwner.RestoreFrame();
        if (!_drawerOpen) SetDrawerOpen(true);
        else if (_wing?.Visible == true) _wing.Activate();
        else PreviewOwner.Activate();
    }
}
