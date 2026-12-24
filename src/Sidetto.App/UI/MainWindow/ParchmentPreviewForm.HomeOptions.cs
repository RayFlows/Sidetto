// 文件职责：在首页和已连接窗口间复用设置控件。通用默认值单独编辑，不借用正在连接的账户。
using Microsoft.Win32;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private Panel _displayOptions = null!;
    private SettingsList _inputOptions = null!;
    private TableLayoutPanel _liveStack = null!, _displayStack = null!, _inputStack = null!, _defaultStack = null!;
    private SettingsActionRow _restoreRow = null!, _roleRow = null!, _removeRow = null!, _assistantRow = null!;
    private SettingsCaption _sizeHint = null!, _inputHint = null!, _managementHint = null!;
    private SettingsSwitch _remindAccess = null!;
    private int _displaySlot, _inputSlot;

    /// <summary>连接后只保留正在使用的会话控制、画面与输入，以及返回详情的入口。</summary>
    private void BuildLiveOptions(TableLayoutPanel options)
    {
        _liveStack = options;
        _displayOptions = BuildCompactSettingsPanel();
        _displaySlot = options.Controls.Count;
        options.Controls.Add(_displayOptions);
        options.Controls.Add(SectionHeading(UiText.HomeInput));
        _inputSlot = options.Controls.Count;
        options.Controls.Add(_inputOptions);
        options.Controls.Add(SectionHeading(UiText.HomeSettingsTitle));
        var links = new SettingsList();
        _assistantRow = new SettingsActionRow(UiText.ShowAssistant, _bodyFont, (_, _) =>
        {
            if (!_restricted && AssistantEnabled && _desktopReady) _assistant?.RequestOpen();
        });
        links.AddRow(_assistantRow);
        links.AddRow(new SettingsActionRow(UiText.HomeDetails, _bodyFont, (_, _) => ReturnToDetails(), true));
        links.AddRow(new SettingsActionRow(UiText.HomeGeneral, _bodyFont, (_, _) => ReturnToDetails(true), true));
        options.Controls.Add(links);
    }

    /// <summary>只在切换首页和预览时改变控件容器，保留原实例的事件订阅和设置值。</summary>
    private void HostConnectionOptions(bool live)
    {
        if (_displayOptions.Parent == (live ? _liveStack : _displayStack)) return;
        _displayStack.SuspendLayout();
        _inputStack.SuspendLayout();
        _liveStack.SuspendLayout();
        try
        {
            var display = live ? _liveStack : _displayStack;
            var input = live ? _liveStack : _inputStack;
            display.Controls.Add(_displayOptions);
            display.Controls.SetChildIndex(_displayOptions, live ? _displaySlot : 1);
            input.Controls.Add(_inputOptions);
            input.Controls.SetChildIndex(_inputOptions, live ? _inputSlot : 1);
        }
        finally
        {
            _liveStack.ResumeLayout(true);
            _displayStack.ResumeLayout(true);
            _inputStack.ResumeLayout(true);
        }
    }

    /// <summary>为右侧设置页创建带原生滚动的单列内容区。</summary>
    private TableLayoutPanel HomeStack(HomePage page)
    {
        var viewport = new PaperScrollPage { BackColor = CardLight };
        var content = Column();
        viewport.SetPageContent(content);
        RegisterHomePage(page, viewport);
        return content;
    }

    /// <summary>分组延续原抽屉行高和内缩分隔线，外层宽度由正文区决定。</summary>
    private static TableLayoutPanel Column()
    {
        var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return content;
    }

    /// <summary>按账户与应用分开排布设置。跨账户不可用的操作保留原因，不提供未隔离的入口。</summary>
    private void BuildHomeOptions()
    {
        _credentialsRow = _tabs[HomePage.Credentials];
        _startupInventoryRow = _tabs[HomePage.Startup];
        _workspaceRow = new SettingsActionRow(UiText.Workspace, _bodyFont, OpenWorkspacePage);
        _shell.Disposed += (_, _) => _workspaceRow.Dispose();
        _displayStack = HomeStack(HomePage.Display);
        _displayStack.Controls.Add(SectionHeading(UiText.DisplayAudio, true));
        // BuildLiveOptions 已经创建了这套控件。连接前的详情页和连接后的设置抽屉
        // 只移动同一实例，避免两个页面各自保存一份当前账户设置。
        _sizeHint = SettingsCaption.Footnote(UiText.HomeSizeLock, _labelFont);
        _displayStack.Controls.Add(_sizeHint);
        _displayStack.Controls.Add(SettingsCaption.Footnote(UiText.DisplayHint, _labelFont));
        var restore = new SettingsList(16);
        _restoreRow = new SettingsActionRow(UiText.HomeRestore, _bodyFont, RestoreHomeDefaults);
        restore.AddRow(_restoreRow);
        _displayStack.Controls.Add(restore);
        _inputStack = HomeStack(HomePage.Input);
        _inputStack.Controls.Add(SectionHeading(UiText.HomeInput, true));
        _inputHint = SettingsCaption.Footnote(UiText.CrossUnavailable, _labelFont);
        _inputStack.Controls.Add(_inputHint);
        HostConnectionOptions(false);
        var startup = HomeStack(HomePage.Startup);
        startup.Controls.Add(SettingsCaption.Footnote(AdministratorPrivilegeHint, _bodyFont));
        startup.Controls.Add(SettingsCaption.Footnote(UiText.CrossUnavailable, _labelFont));
        HomeStack(HomePage.Assistant).Controls.Add(SettingsCaption.Footnote(UiText.CrossUnavailable, _bodyFont));
        var manage = HomeStack(HomePage.Manage);
        _managementHint = SettingsCaption.Footnote("", _bodyFont);
        manage.Controls.Add(_managementHint);
        var actions = new SettingsList(14);
        _roleRow = new SettingsActionRow(UiText.ChangeRole, _bodyFont, (_, _) => EditAccount(false, true), true);
        actions.AddRow(_roleRow);
        _removeRow = new SettingsActionRow(UiText.DeleteOwn, _bodyFont, (_, _) =>
        {
            if (_displayAccount is { } account && _accounts.Administrator is { } admin) DeleteAccount(account, admin);
        }) { ForeColor = StatusErr };
        actions.AddRow(_removeRow);
        manage.Controls.Add(actions);
        var general = HomeStack(HomePage.General);
        general.SuspendLayout();
        general.Controls.Add(SectionHeading(Program.DisplayName, true));
        AddStartupPermissionSetting(general);
        var preferences = new SettingsList(10);
        _remindAccess = new SettingsSwitch(UiText.HomeRemind, _bodyFont) { Checked = true };
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_settingsKey);
            _remindAccess.Checked = key?.GetValue("HideConnectionAccessReminder") is not 1;
        }
        catch (Exception ex) when (IsDisplayable(ex)) { _remindAccess.Checked = true; }
        _remindAccess.CheckedChanged += (_, _) =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(_settingsKey);
                key.SetValue("HideConnectionAccessReminder", _remindAccess.Checked ? 0 : 1);
            }
            catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.ElevationSaveError, ex); }
        };
        preferences.AddRow(_remindAccess);
        preferences.AddRow(BuildLanguageSelector());
        preferences.AddRow(CreatePreferenceEntry(UiText.GlobalShortcuts, AddSettingsHotkey));
        preferences.AddRow(CreatePreferenceEntry(UiText.Appearance, AddDecorationSettings));
        general.Controls.Add(preferences);
        general.Controls.Add(SectionHeading(UiText.HomeDefaults));
        general.Controls.Add(SettingsCaption.Footnote(UiText.HomeDefaultsHint, _labelFont));
        _defaultStack = Column();
        general.Controls.Add(_defaultStack);
        AddUpdateSettings(general);
        general.ResumeLayout(true);
    }

    /// <summary>仅在普通权限连接时提示；用户选择继续后才记住不再提醒的偏好。</summary>
    private bool ConfirmHomeAccess()
    {
        if (_administrator == true || !_remindAccess.Checked) return true;
        using var dialog = new PaperDialog(Program.DisplayName, UiText.HomeRights, UiText.HomeRightsHint);
        var silence = new CheckBox { Text = UiText.HomeSilence, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        dialog.AddOptions(silence);
        dialog.AddConfirmation(UiText.HomeContinue);
        if (_showAccountDialog(dialog) != DialogResult.OK) return false;
        if (silence.Checked) _remindAccess.Checked = false;
        return true;
    }

    /// <summary>真实的账户角色和子会话归属决定管理入口是否可用。</summary>
    private void UpdateManagement()
    {
        bool free = _accounts.Separate && _accounts.Problem == null && !_accounts.HasSession && !_keepPreviewRunning;
        _roleRow.Enabled = free && _accounts.Administrator is { } admin && _accounts.CanAssign(!admin, _accounts.Selected);
        _removeRow.Enabled = free;
        _managementHint.Text = !free ? UiText.SessionBlocked : !_roleRow.Enabled ? UiText.RoleFull : _accounts.Selected.Qualified;
    }

    /// <summary>恢复时核对当前选中身份，重读并回填界面。已连接或已断开时均保留原分辨率。</summary>
    private void RestoreHomeDefaults(object? sender, EventArgs e)
    {
        if (_displayAccount is not { } target) return;
        try
        {
            using var dialog = new PaperDialog(Program.DisplayName, UiText.HomeRestore, string.Format(UiText.HomeRestoreText, target.Name));
            dialog.AddConfirmation(UiText.HomeRestore);
            if (_showAccountDialog(dialog) != DialogResult.OK) return;
            RequireIdle();
            _accounts.Require(target, null);
            if (!_accountPreferences.RestoreDefaults(target.Sid)) throw new IOException(UiText.AccountPreferencesUnavailable);
            _preferencesSid = null;
            LoadAccountPreferences();
            RefreshSessionStatus();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.HomeRestore, ex); }
    }

    /// <summary>只在用户打开通用设置时读回默认值。编辑默认值不修改预览控件或当前音量。</summary>
    private void RefreshDefaults()
    {
        _defaultStack.SuspendLayout();
        try
        {
            while (_defaultStack.Controls.Count != 0) _defaultStack.Controls[0].Dispose();
            var defaults = _accountPreferences.EditDefaults();
            var list = new SettingsList(8);
            _defaultStack.Controls.Add(list);
            var size = new PaperComboBox(UiText.RemoteResolution) { Font = _bodyFont };
            foreach (var preset in RemoteDesktopResolution.Common) size.Items.Add(new ResolutionOption(preset.ToString(), preset));
            size.Items.Add(new ResolutionOption(UiText.Custom, null));
            list.AddRow(size);
            var width = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right };
            var height = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right };
            var w = new SettingsInputRow(UiText.Width, width, _bodyFont);
            var h = new SettingsInputRow(UiText.Height, height, _bodyFont);
            list.AddRow(w);
            list.AddRow(h);
            var scale = new PaperComboBox(UiText.Scaling) { Font = _bodyFont };
            scale.Items.AddRange([new ScalingModeOption(UiText.FitWindow, PreviewScalingMode.Adaptive),
                new ScalingModeOption(UiText.ActualSize, PreviewScalingMode.OneToOne)]);
            list.AddRow(scale);
            var aspect = new SettingsSwitch(UiText.KeepAspect, _bodyFont);
            list.AddRow(aspect);
            var mute = new SettingsSwitch(UiText.Mute, _bodyFont);
            var clipboard = new SettingsSwitch(UiText.ShareClipboard, _bodyFont);
            var mouse = new SettingsSwitch(UiText.GameMouse, _bodyFont);
            list.AddRow(mute);
            list.AddRow(clipboard);
            list.AddRow(mouse);
            bool syncing = false;
            void Read()
            {
                syncing = true;
                var d = defaults.Display;
                size.SelectedItem = size.Items.OfType<ResolutionOption>().First(x => x.Resolution == null || !defaults.CustomResolution && x.Resolution == d.Resolution);
                w.Visible = h.Visible = size.SelectedItem is ResolutionOption { Resolution: null };
                width.Text = d.Resolution.Width.ToString();
                height.Text = d.Resolution.Height.ToString();
                scale.SelectedItem = scale.Items.OfType<ScalingModeOption>().Single(x => x.Mode == d.ScalingMode);
                aspect.Enabled = d.ScalingMode == PreviewScalingMode.Adaptive;
                aspect.Checked = d.PreserveAspectRatio;
                mute.Checked = defaults.Muted;
                clipboard.Checked = defaults.ShareClipboard;
                mouse.Checked = defaults.GameMouse;
                syncing = false;
            }
            Read();
            void Save(object? field, EventArgs args)
            {
                if (syncing || list.IsDisposed || list.Disposing || size.ConfirmedItem is not ResolutionOption preset ||
                    scale.ConfirmedItem is not ScalingModeOption mode) return;
                var resolution = preset.Resolution ?? (field == size ? defaults.LastCustomResolution : null) ?? defaults.Display.Resolution;
                if (field is TextBox box)
                {
                    if (!int.TryParse(box.Text, out int n) || n is < 200 or > 8192)
                    {
                        Read();
                        if (box.Visible) _commandHints.Show(UiText.DimensionRange, box, 0, box.Height, 2400);
                        return;
                    }
                    resolution = box == width ? new(n, resolution.Height) : new(resolution.Width, n);
                }
                bool saved = field == mute ? defaults.SaveMuted(mute.Checked) : field == clipboard ? defaults.SaveClipboard(clipboard.Checked) :
                    field == mouse ? defaults.SaveGameMouse(mouse.Checked) :
                    defaults.SaveDisplay(new(resolution, mode.Mode, aspect.Checked), preset.Resolution == null);
                if (!saved) PaperDialog.Tell(this, UiText.HomeDefaults, UiText.AccountPreferencesUnavailable, error: true);
                Read();
            }
            size.ConfirmedItemChanged += Save;
            scale.ConfirmedItemChanged += Save;
            foreach (var box in new[] { width, height })
            {
                box.Leave += Save;
                box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(box, e); } };
            }
            foreach (var toggle in new[] { aspect, mute, clipboard, mouse }) toggle.CheckedChanged += Save;
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            _defaultStack.Controls.Add(SettingsCaption.Footnote(UiText.AccountPreferencesUnavailable, _labelFont));
        }
        finally { _defaultStack.ResumeLayout(true); }
    }
}
