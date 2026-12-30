// 文件职责：在首页和已连接窗口间复用设置定义。通用默认值单独编辑，不借用正在连接的账户。
using System.Globalization;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private TableLayoutPanel _liveStack = null!, _displayStack = null!, _defaultStack = null!;
    private HomeDefaultsEditor? _defaultsEditor;
    private SettingsActionRow _restoreRow = null!, _assistantRow = null!;
    private SettingsCaption _startupHint = null!;
    private readonly List<(SettingsCaption Size, SettingsCaption Input)> _viewHints = [];

    /// <summary>每个窗口固定自己的控件树，账户参数与校验入口共用。</summary>
    private TableLayoutPanel BuildConnectionSection()
    {
        var stack = Column();
        var input = new SettingsList();
        stack.Controls.Add(SectionHeading(UiText.DisplayAudio, compact: true, bottomGap: 4));
        stack.Controls.Add(BuildCompactSettingsPanel(input));
        var sizeHint = SettingsCaption.Footnote(UiText.HomeSizeLock, _labelFont);
        stack.Controls.Add(sizeHint);
        stack.Controls.Add(SectionHeading(UiText.HomeInput, compact: true, bottomGap: 4));
        stack.Controls.Add(input);
        var inputHint = SettingsCaption.Footnote(UiText.HomeClipboardHint, _labelFont);
        stack.Controls.Add(inputHint);
        _viewHints.Add((sizeHint, inputHint));
        return stack;
    }

    private void BuildLiveOptions(TableLayoutPanel options)
    {
        _liveStack = options;
        options.Controls.Add(BuildConnectionSection());
        options.Controls.Add(SectionHeading(UiText.HomeMore));
        var links = new SettingsList();
        links.AddRow(new SettingsActionRow(UiText.HomeSettings, _bodyFont, (_, _) => OpenHomeSettings(HomePage.Display), true));
        links.AddRow(new SettingsActionRow(UiText.HomeGeneral, _bodyFont, (_, _) => OpenHomeSettings(HomePage.General), true));
        options.Controls.Add(links);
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
        _workspaceRow = _workLink;
        _displayStack = HomeStack(HomePage.Display);
        _displayStack.Controls.Add(BuildConnectionSection());
        var restore = new SettingsList(topGap: 8);
        _restoreRow = new SettingsActionRow(UiText.HomeRestore, _bodyFont, RestoreHomeDefaults);
        restore.AddRow(_restoreRow);
        _displayStack.Controls.Add(restore);
        var startup = HomeStack(HomePage.Startup);
        _startupHint = SettingsCaption.Footnote(AdministratorPrivilegeHint, _bodyFont);
        startup.Controls.Add(_startupHint);
        HomeStack(HomePage.Assistant).Controls.Add(SettingsCaption.Footnote(UiText.HomeAssistantUnavailable, _bodyFont));
        BuildGeneralSettings();
    }

    /// <summary>通用设置在同一个滚动页直接编辑。快捷键、样式和更新入口只创建一次。</summary>
    private void BuildGeneralSettings()
    {
        var general = HomeStack(HomePage.General);
        general.SuspendLayout();
        general.Controls.Add(SectionHeading(UiText.HomePreferences));
        var preferences = new SettingsList();
        preferences.AddRow(BuildLanguageSelector());
        preferences.AddRow(BuildSessionCloseSelector());
        general.Controls.Add(preferences);
        general.Controls.Add(SectionHeading(UiText.GlobalShortcuts));
        AddSettingsHotkey(general);
        general.Controls.Add(BuildAppearanceOptions());
        general.Controls.Add(SectionHeading(UiText.HomeDefaults));
        general.Controls.Add(SettingsCaption.Footnote(UiText.HomeDefaultsHint, _labelFont));
        _defaultStack = Column();
        general.Controls.Add(_defaultStack);
        general.Controls.Add(SectionHeading(UiText.HomeUpdates));
        AddUpdateSettings(general);
        general.ResumeLayout(true);
    }

    /// <summary>两种装扮与三种按钮共用一行。两组间留出纸面，标题分别与各自的分组对齐。</summary>
    private TableLayoutPanel BuildAppearanceOptions()
    {
        var themes = Enum.GetValues<HomeTheme>().Select(theme => new HomeThemeOption(
            theme, _labelFont, theme == _previewPreferences.Theme)).ToArray();
        foreach (var option in themes)
            option.CheckedChanged += (_, _) => { if (option.Checked) ChangeTheme(option.Theme); };
        var styles = BuildStyleOptions();
        var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 2 };
        var gap = new ColumnStyle(SizeType.Absolute);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, themes.Length));
        row.ColumnStyles.Add(gap);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, styles.ColumnCount));
        DrawerMetrics.Bind(row, () => gap.Width = row.LogicalToDeviceUnits(16));
        row.Controls.Add(SectionHeading(UiText.HomeTheme), 0, 0);
        row.Controls.Add(SectionHeading(UiText.ButtonStyle), 2, 0);
        row.Controls.Add(AppearanceOption.Group(UiText.HomeTheme, themes), 0, 1);
        row.Controls.Add(styles, 2, 1);
        return row;

        void ChangeTheme(HomeTheme next)
        {
            if (next == _previewPreferences.Theme) return;
            if (_previewPreferences.SaveHomeTheme(next))
                ApplyHomeParchment(next == HomeTheme.Parchment);
            else
            {
                themes.Single(option => option.Theme == _previewPreferences.Theme).Checked = true;
                _showError(UiText.HomeTheme, UiText.HomeThemeSaveError);
            }
        }
    }

    private PaperComboBox? _closeSelector;

    /// <summary>关闭偏好对两类账户生效，选择自动注销时先说明下次不再询问。</summary>
    private PaperComboBox BuildSessionCloseSelector()
    {
        var selector = _closeSelector = new PaperComboBox(UiText.SessionCloseSetting) { Font = _bodyFont };
        selector.Items.AddRange([UiText.SessionAsk, UiText.SessionHide, UiText.Disconnect, UiText.SignOutChild]);
        selector.SelectedIndex = (int)_previewPreferences.OnSessionWindowClose;
        selector.ConfirmedItemChanged += (_, _) =>
        {
            var next = (SessionWindowAction)selector.SelectedIndex;
            if (next == _previewPreferences.OnSessionWindowClose) return;
            if (next == SessionWindowAction.SignOut)
            {
                using var dialog = new PaperDialog(Program.DisplayName, UiText.SessionCloseSetting, UiText.SessionAlwaysSignOut);
                dialog.AddConfirmation(UiText.Ok);
                if (_showAccountDialog(dialog) != DialogResult.OK)
                {
                    selector.SelectedIndex = (int)_previewPreferences.OnSessionWindowClose;
                    return;
                }
            }
            RememberSessionClose(next);
        };
        return selector;
    }

    /// <summary>弹窗和通用设置共用同一选择。保存失败时恢复原值，不能让下次的行为与显示不一致。</summary>
    private void RememberSessionClose(SessionWindowAction action)
    {
        bool saved = _previewPreferences.SaveSessionWindowClose(action);
        if (_closeSelector != null) _closeSelector.SelectedIndex = (int)_previewPreferences.OnSessionWindowClose;
        if (!saved) _showError(UiText.SessionCloseSetting, UiText.SessionCloseSaveError);
    }

    /// <summary>权限状态无法确认时也不读取连接密码；旧版的忽略提醒偏好不能跳过检查。</summary>
    private bool ConfirmHomeAccess()
    {
        if (_administrator == true) return true;
        _showError(UiText.HomeRights, _administrator == null ? UiText.AdminCheckFailed : UiText.StandardActive);
        return false;
    }

    /// <summary>独立账户的操作随凭据页一同销毁，确认时再次核实打开此页时的身份。</summary>
    private TableLayoutPanel? BuildManagement(LoginAccount target)
    {
        bool free = _accounts.Problem == null && !_accounts.HasSession && !_keepPreviewRunning;
        bool canAdd = free && _accounts.CanCreate;
        if (!canAdd && !_accounts.Separate) return null;
        var group = Column();
        if (_accounts.Separate && _accounts.Administrator == false)
            AddRemoteLogon(group, target, _accounts.Existing);
        group.Controls.Add(SectionHeading(UiText.HomeManage));
        bool canChange = free && _accounts.Administrator is bool admin && _accounts.CanAssign(!admin, target);
        if (_accounts.Separate && !canChange)
            group.Controls.Add(SettingsCaption.Footnote(free ? UiText.HomeRoleFull : UiText.SessionBlocked, _labelFont));
        var actions = new SettingsList();
        if (canAdd)
            actions.AddRow(new SettingsActionRow(UiText.CreateOwn, _bodyFont, (_, _) => EditAccount(true), true));
        if (_accounts.Separate && _accounts.Administrator is bool currentRole)
        {
            actions.AddRow(new SettingsActionRow(UiText.ChangeRole, _bodyFont, (_, _) => EditAccount(false, true), true)
                { Enabled = canChange });
            actions.AddRow(new SettingsActionRow(UiText.DeleteOwn, _bodyFont, (_, _) => DeleteAccount(target, currentRole))
                { Enabled = free, ForeColor = StatusErr });
        }
        group.Controls.Add(actions);
        return group;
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

    /// <summary>首次打开通用设置时创建控件，之后每次进入只重读其他窗口可能改过的默认值。</summary>
    private void RefreshDefaults()
    {
        _defaultStack.SuspendLayout();
        try
        {
            _defaultsEditor ??= new HomeDefaultsEditor(this, _defaultStack);
            _defaultsEditor.Reload();
        }
        finally { _defaultStack.ResumeLayout(true); }
    }

    /// <summary>新账户的默认选项单独绑定到默认值快照，不触发当前账户的画面、音量或输入操作。</summary>
    private sealed class HomeDefaultsEditor
    {
        private readonly ParchmentPreviewForm _home;
        private readonly SettingsList _rows = new(8);
        private readonly SettingsCaption _unavailable;
        private readonly PaperComboBox _size = new(UiText.RemoteResolution), _scale = new(UiText.Scaling);
        private readonly TextBox _width, _height;
        private readonly SettingsSwitch _aspect, _mute, _clipboard, _mouse;
        private AccountConnectionPreferences? _defaults;

        /// <summary>将编辑行和错误提示交给通用设置页管理，只在首次挂载时订阅事件。</summary>
        internal HomeDefaultsEditor(ParchmentPreviewForm home, TableLayoutPanel stack)
        {
            _home = home;
            _size.Font = _scale.Font = home._bodyFont;
            foreach (var preset in RemoteDesktopResolution.Common)
                _size.Items.Add(new ResolutionOption(preset.ToString(), preset));
            _size.Items.Add(new ResolutionOption(UiText.Custom, null));
            _size.ConfirmedItemChanged += Save;
            _rows.AddRow(_size);
            _width = AddDimension(UiText.Width);
            _height = AddDimension(UiText.Height);
            _scale.Items.AddRange([new ScalingModeOption(UiText.FitWindow, PreviewScalingMode.Adaptive),
                new ScalingModeOption(UiText.ActualSize, PreviewScalingMode.OneToOne)]);
            _scale.ConfirmedItemChanged += Save;
            _rows.AddRow(_scale);
            _aspect = AddSwitch(UiText.KeepAspect);
            _mute = AddSwitch(UiText.Mute);
            _clipboard = AddSwitch(UiText.ShareClipboard);
            _mouse = AddSwitch(UiText.GameMouse);
            _unavailable = SettingsCaption.Footnote(UiText.AccountPreferencesUnavailable, home._labelFont);
            stack.Controls.Add(_rows);
            stack.Controls.Add(_unavailable);
        }

        /// <summary>自定义尺寸仅在回车或离开字段时提交。</summary>
        private TextBox AddDimension(string caption)
        {
            var box = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right, ImeMode = ImeMode.Disable };
            box.Leave += Save;
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                Save(box, e);
            };
            _rows.AddRow(new SettingsInputRow(caption, box, _home._bodyFont));
            return box;
        }

        /// <summary>将开关绑定到默认值编辑器自己的保存事件。</summary>
        private SettingsSwitch AddSwitch(string caption)
        {
            var toggle = new SettingsSwitch(caption, _home._bodyFont);
            toggle.CheckedChanged += Save;
            _rows.AddRow(toggle);
            return toggle;
        }

        /// <summary>读取失败时停用旧快照并隐藏控件；下次打开成功后仍可用原控件编辑。</summary>
        internal void Reload()
        {
            _defaults = null;
            try { Bind(_home._accountPreferences.EditDefaults()); }
            catch (Exception ex) when (IsDisplayable(ex))
            {
                _rows.Visible = false;
                _unavailable.Visible = true;
            }
        }

        /// <summary>整组回填完成后才允许保存，避免下拉框、开关和尺寸行的联动写回旧值。</summary>
        private void Bind(AccountConnectionPreferences defaults)
        {
            _defaults = null;
            _rows.SuspendLayout();
            try
            {
                var display = defaults.Display;
                _size.SelectedItem = _size.Items.OfType<ResolutionOption>().First(item =>
                    item.Resolution == null || !defaults.CustomResolution && item.Resolution == display.Resolution);
                _width.Text = display.Resolution.Width.ToString(CultureInfo.InvariantCulture);
                _height.Text = display.Resolution.Height.ToString(CultureInfo.InvariantCulture);
                _width.Parent!.Visible = _height.Parent!.Visible = _size.ConfirmedItem is ResolutionOption { Resolution: null };
                _scale.SelectedItem = _scale.Items.OfType<ScalingModeOption>().Single(item => item.Mode == display.ScalingMode);
                _aspect.Enabled = display.ScalingMode == PreviewScalingMode.Adaptive;
                _aspect.Checked = display.PreserveAspectRatio;
                _mute.Checked = defaults.Muted;
                _clipboard.Checked = defaults.ShareClipboard;
                _mouse.Checked = defaults.GameMouse;
                _unavailable.Visible = false;
                _rows.Visible = true;
            }
            finally { _rows.ResumeLayout(true); }
            _defaults = defaults;
        }

        /// <summary>只合并本次编辑的字段。失败时重读已保存的默认值，避免将临时值留给下次编辑。</summary>
        private void Save(object? field, EventArgs args)
        {
            if (_defaults is not { } defaults || _rows.IsDisposed || _rows.Disposing) return;
            bool saved;
            if (field == _mute) saved = defaults.SaveMuted(_mute.Checked);
            else if (field == _clipboard) saved = defaults.SaveClipboard(_clipboard.Checked);
            else if (field == _mouse) saved = defaults.SaveGameMouse(_mouse.Checked);
            else saved = SaveDisplay(defaults, field);
            if (saved) Bind(defaults);
            else
            {
                Reload();
                _home._showError(UiText.HomeDefaults, UiText.AccountPreferencesUnavailable);
            }
        }

        /// <summary>切回自定义时恢复上次的尺寸；非法输入只提示当前字段，不覆盖已保存的设置。</summary>
        private bool SaveDisplay(AccountConnectionPreferences defaults, object? field)
        {
            if (_size.ConfirmedItem is not ResolutionOption preset || _scale.ConfirmedItem is not ScalingModeOption mode)
                return true;
            var current = defaults.Display.Resolution;
            var resolution = preset.Resolution ?? (field == _size ? defaults.LastCustomResolution : null) ?? current;
            if (field is TextBox box)
            {
                if (preset.Resolution != null) return true;
                if (!int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pixels) ||
                    pixels is < 200 or > 8192)
                {
                    if (box.Visible) _home._commandHints.Show(UiText.DimensionRange, box, 0, box.Height, 2400);
                    return true;
                }
                resolution = box == _width ? new(pixels, current.Height) : new(current.Width, pixels);
                if (resolution == current) return true;
            }
            return defaults.SaveDisplay(new(resolution, mode.Mode, _aspect.Checked), preset.Resolution == null);
        }
    }
}
