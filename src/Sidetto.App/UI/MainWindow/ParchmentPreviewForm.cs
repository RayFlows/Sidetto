/*
 * 文件名称：ParchmentPreviewForm.cs
 * 文件职责：
 *   装配预览面板与桌面功能模块，协调窗口事件、状态轮询和界面刷新。
 *   账户首页保留在主窗；连接时由独立铜框窗口承载原生 RDP 面板。
 *   功能完整性：与 ClassicPreviewForm 保持功能对等，不裁减任何会话操作。
 *
 * 安全边界：
 *   - 保存前交给 Windows 验证，保存项由当前用户的 Windows 凭据管理器保管，连接时交给本机 RDP 控件。
 *   - 关闭预览只收起画面；退出应用时确认注销目标，由 Windows 再核对父子关系。
 *   - 不在标题、日志或控件 Text 中暴露密码。
 */

using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.Processes;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>羊皮纸剪纸风格的子会话预览窗口。</summary>
internal sealed partial class ParchmentPreviewForm : BronzeFramedForm
{
    private static readonly Color CardLight   = Color.FromArgb(244, 238, 224);
    private static readonly Color TextOnLight = Color.FromArgb(72,  48,  48);  // 浅底文字
    private static readonly Color TextMuted   = Color.FromArgb(103, 82, 65);  // 纸面上的次要文字
    private static readonly Color StatusWarn  = Color.FromArgb(192, 144, 72);  // 警告/等待
    private static readonly Color StatusErr   = Color.FromArgb(150, 80,  72);  // 错误

    // ── 服务 ─────────────────────────────────────────────────────────────
    private readonly ISessionInspector _sessionInspector;
    private readonly Func<Task> _enableChildSessions;
    private readonly Action<WindowsChildSessionCredentials?> _requestPreviewConnection;
    private readonly CredentialConnectionGuide _credentialGuide;
    private readonly Func<(CredentialChoice Choice, bool Remember)> _askLoginMethod;
    private readonly WindowsChildSessionTerminator _sessionTerminator = new();
    private readonly AccountVault _vault;
    private readonly Func<PaperDialog, DialogResult> _showAccountDialog;
    private readonly bool _registerDesktopKeys;
    private readonly CredentialSaveCheck _credentialCheck;
    private readonly string _settingsKey;
    private readonly ActivityLog _activityLog;
    private readonly PreviewPreferences _previewPreferences;
    private readonly AccountPreviewPreferences _accountPreferences;
    private IPreviewPreferences _connectionPreferences;
    private readonly ChildSessionPreviewPanel _previewPanel;
    private readonly PreviewHostWindow? _previewHost;
    // 账户主页保持纯品牌标题；连接状态标题只给独立的 RDP 画面窗口。
    private string _rdpCaption = Program.DisplayName;
    private readonly System.Windows.Forms.Timer _refreshTimer = new();

    // ── UI 控件引用 ───────────────────────────────────────────────────────
    private Panel?  _centerCard;
    private ReconnectSurface? _reconnectSurface;
    private Label?  _systemText;
    private EditionIndicator? _editionIndicator;
    private Label?  _checkCapabilityIcon;
    private Label?  _checkCapabilityText;
    private Label?  _checkParentIcon;
    private Label?  _checkParentText;
    private Label?  _childSessionIcon, _childSessionText;
    private Label?  _connectionIcon, _connectionText;
    private Label?  _checkRdpIcon, _checkRdpText;
    private Label?  _checkCredentialIcon, _checkCredentialText;
    private Button? _enableChildButton, _configureCredentialsButton;
    private Button? _connectButton;
    private Button _homeSignOut = null!;
    private readonly ToolTip _commandHints = new();
    private Control? _sessionCommands;
    private Button? _credentialsRow;
    private Panel? _drawerPages;
    private PaperScrollPage? _overview;
    private Label? _drawerTitle;
    private Button? _drawerBack;
    private Button? _disconnectCommand, _logoffCommand;
    private SettingsComboBox? _resolutionSelector;
    private TextBox?         _customWidthSelector;
    private TextBox?         _customHeightSelector;
    private SettingsComboBox? _scalingModeSelector;
    private CheckBox?        _preserveAspectRatioToggle;
    private CheckBox?        _muteAudioToggle;
    private SettingsSwitch?  _relativeMouseToggle;
    private ActivityLogView? _eventLog;
    private bool _canDisconnect;
    private bool _canLogoff;

    // ── 状态 ─────────────────────────────────────────────────────────────
    private bool _refreshInProgress;
    private PreviewSharing _sharing = null!;
    private PreviewProgress? CurrentProgress => _remoteControl.Progress;
    private bool _awaitingReconnect;
    private bool _childNeedsUnlock;
    private bool _synchronizingDisplaySettings;
    private string _lastVerifiedChild = string.Empty;
    private string _lastTransientStatus = string.Empty;
    private string? _lastPollError;
    private string? _lastWindowsSessionStatus;
    private readonly Font _titleFont = TheatreTypography.Create(19, FontStyle.Bold);
    private readonly Font _drawerTitleFont = TheatreTypography.Create(13, FontStyle.Bold);
    private readonly Font _drawerArrowFont = new("Segoe MDL2 Assets", 12F);
    private readonly Font _captionFont = TheatreTypography.Create(9.5f);
    private readonly Font _sectionFont = TheatreTypography.Create(11, FontStyle.Bold);
    private readonly Font _bodyFont = TheatreTypography.Create(11);
    private readonly Font _labelFont = TheatreTypography.Create(9);

    /// <summary>创建默认验收窗口。初始状态只读取系统信息，由用户发起连接。</summary>
    public ParchmentPreviewForm() : this(new WindowsChildSessionCredentialStore(), accountHome: true) { }

    /// <summary>建立实际主窗口。正式入口使用构建指定的更新源及用户偏好；界面验收可隔离凭据、发行数据和更新偏好。</summary>
    internal ParchmentPreviewForm(WindowsChildSessionCredentialStore credentialStore, string? logDirectory = null,
        Action<string>? openFolder = null, bool pollSessions = true, ISessionInspector? sessionInspector = null,
        Func<Task>? enableChildSessions = null, ReleaseUpdateFeed? updateFeed = null, string settingsKey = StartupElevation.SettingsKey,
        Action<WindowsChildSessionCredentials?>? requestPreviewConnection = null,
        StartupInventory? startupInventory = null, Func<(CredentialChoice Choice, bool Remember)>? askLoginMethod = null,
        IRemoteControlProvider? remoteProvider = null, CredentialSaveCheck? credentialCheck = null,
        Func<RemoteAppInstallations>? readRemoteApps = null, ILocalAccounts? localAccounts = null,
        AccountVault? vault = null, bool registerDesktopKeys = true,
        Func<PaperDialog, DialogResult>? showAccountDialog = null,
        ISharedWorkspaceService? workspace = null, bool accountHome = false)
    {
        _accountHome = accountHome;
        _updates = updateFeed ?? ReleaseUpdateFeed.FromBuild();
        _settingsKey = settingsKey;
        _registerDesktopKeys = registerDesktopKeys;
        _accounts = new(localAccounts ?? new WindowsLocalAccounts(settingsKey));
        _updatePreferences = new(settingsKey);
        _previewPreferences = new(settingsKey);
        _accountPreferences = new(settingsKey);
        _connectionPreferences = _previewPreferences;
        InitializeShortcuts();
        _previewPanel = new(_previewPreferences.Display, ChildSessionAudioMode.RedirectToThisComputer,
            surface => new PaperScrollPage(surface) { BackColor = CardLight });
        _startupInventory = startupInventory ?? new StartupInventory(logDirectory == null
            ? Path.Combine(UserDataMigration.Root, "StartupInventory")
            : Path.Combine(logDirectory, "StartupInventory"));
        _watchSessionChanges = pollSessions && sessionInspector is null;
        if (_watchSessionChanges && typeof(Program).Assembly == System.Reflection.Assembly.GetEntryAssembly())
            _assistant = new AssistantLink(AppendLog, new WindowsChildSessionProcessLauncher());
        ReadAssistantSettings();
        _recovery = new(WindowsParentSessionRecovery.RecoverAsync, AppendLog);
        _remoteControl = new(remoteProvider ?? new UuRemoteProvider(), this);
        _readRemoteApps = readRemoteApps ?? RemoteAppInstallations.Read;
        ReadRemoteSettings();
        _sessionInspector = sessionInspector ?? new WindowsSessionInspector();
        _enableChildSessions = enableChildSessions ?? ChildSessionEnableCommand.EnableAsync;
        _requestPreviewConnection = requestPreviewConnection ?? (credentials =>
        {
            if (_expectedSession is { } bound) _previewPanel.PreviewControl.ReconnectPreview(bound, credentials);
            else _previewPanel.PreviewControl.ConnectPreview(credentials);
        });
        _vault = vault ?? AccountVault.Windows(credentialStore);
        _showAccountDialog = showAccountDialog ?? (dialog => dialog.ShowDialog(DialogHost));
        _credentialCheck = credentialCheck ?? new();
        _credentialGuide = new(settingsKey);
        _askLoginMethod = askLoginMethod ?? (() => CredentialReminderDialog.Ask(this));
        _activityLog = new(logDirectory, openFolder, AppendLogLine);
        _sharedWorkspace = workspace ?? CreateDefaultWorkspaceService();
        Program.ApplyIdentity(this);
        BackColor = BronzeWindowFrame.OuterInk;
        Size work = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        MinimumSize = WindowSizeMemory.MinimumPreviewSize(DeviceDpi, work);
        Size = new Size(Math.Min(1280, work.Width), Math.Min(800, work.Height));
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        ResizeRedraw = true;

        BuildWindowFrame();
        if (_accountHome)
        {
            _previewHost = new PreviewHostWindow(this);
            WindowSizeMemory.Attach(_previewHost, settingsKey, "SessionWindowSize");
            FixHomeSize(work);
        }
        BuildLayout();
        _previewPanel.PreviewControl.ConnectionNotice += OnRdpNotice;
        InitializePreviewInput();
        RefreshPrivilegeCheck();
        BindBackgroundClicks(this);
        // 首次显示后才准备原生控件；从 Windows 凭据管理器切回时也能看到外部修改。
        Activated += RefreshOnActivation;
        Shown += (_, _) =>
        {
            ShowWindowsEdition();
            if (_checkCredentialText?.Text.Length == 0) RefreshCredentialCheck();
            RefreshSessionStatus();
            if (_updates.ProjectFeed is { } feed) _ = CheckProjectNoticeAsync(feed);
            if (_startupUpdates?.Checked == true) _ = CheckUpdatesAsync(startup: true);
            if (!_restricted && _administrator == true && _startupInventory.Preferences().OnLaunch) _ = ScanStartupItemsAsync();
        };
        if (pollSessions) ConfigureRefreshTimer();
        string privilege = _administrator switch { true => UiText.Administrator, false => UiText.StandardUser, null => UiText.AdminUnknown };
        AppendLog(string.Format(UiText.AppStarted, Program.DisplayName, _updates.Current.Text, Environment.OSVersion.Version, privilege));
        RefreshSessionStatus();

        FormClosed += (_, _) =>
        {
            _ = _assistant?.StopAsync();
            // 所属更新窗销毁时可能把焦点还给主窗；不能在提示控件释放后再刷新凭据。
            Activated -= RefreshOnActivation;
            _updateLifetime.Cancel();
            _updateLifetime.Dispose();
            _refreshTimer.Dispose();
            _commandHints.Dispose();
            // 预览窗在主窗 Dispose 之前关闭，先停止接收控件释放时的断开通知。
            _previewPanel.PreviewControl.ConnectionNotice -= OnRdpNotice;
            _previewHost?.CloseFromOwner();
        };
    }

    /// <summary>连接画面所在的顶层窗口，供焦点和游戏鼠标保持正确的窗口归属。</summary>
    private BronzeFramedForm PreviewOwner => (BronzeFramedForm?)_previewHost ?? this;

    private Form DialogHost => _wing?.ContainsFocus == true ? _wing : PreviewOwner.ContainsFocus ? PreviewOwner : this;

    /// <summary>切回仍在使用的主窗时刷新凭据并处理延后的更新提示；关闭期间的焦点归还不触发刷新。</summary>
    private void RefreshOnActivation(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || _confirmingClose || !IsHandleCreated) return;
        RefreshCredentialCheck();
        RefreshHome();
        if (_pendingUpdatePrompt || _pendingNotice != null) BeginInvoke(TryPresentStartupUpdate);
    }

    /// <summary>窗口句柄重建时，重新设置系统菜单与外框合成属性。</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_registerDesktopKeys) RegisterSettingsHotkey();
        RegisterSessionChanges();
        InstallSessionMenu(Handle);
        ConfigureFrameCompositor();
        UpdateFrameGeometry();
    }

    // ── 布局 ─────────────────────────────────────────────────────────────
    /// <summary>在可伸缩的印刷框内承载首页、设置和原生远程桌面。</summary>
    private void BuildLayout()
    {
        Panel mainContainer = new() { Dock = DockStyle.Fill, BackColor = CardLight };
        _workspace = mainContainer;

        // 从准备到断开始终使用同一宿主和原生句柄，不在两个窗口之间搬动 ActiveX。
        _previewPanel.Dock = _accountHome ? DockStyle.Fill : DockStyle.None;
        _previewPanel.Size = mainContainer.ClientSize;
        _previewPanel.BorderStyle = BorderStyle.None;
        mainContainer.Controls.Add(_previewPanel);

        // 抽屉只在显式打开时覆盖预览，关闭后恢复原来的输入焦点。
        _settingsDrawer = BuildSettingsDrawer();
        _settingsDrawer.Visible = false;
        mainContainer.Controls.Add(_settingsDrawer);
        // 把手跨过侧栏左缘，作为工作区的同级窗口才能在原生预览上接收点击。
        _drawerTab = new DrawerCollapseTab(_settingsDrawer.BackColor, TextMuted, _labelFont) { Visible = false };
        _drawerTab.Click += ToggleSettings;
        mainContainer.Controls.Add(_drawerTab);
        mainContainer.DpiChangedAfterParent += (_, _) => PositionSettingsDrawer();

        // 中央卡片（未连接时）
        _centerCard = BuildCenterCard();
        if (_previewHost != null)
        {
            _previewHost.Mount(mainContainer);
            FrameContent = _centerCard;
            Controls.Add(_centerCard);
        }
        else
        {
            FrameContent = mainContainer;
            Controls.Add(mainContainer);
            mainContainer.Controls.Add(_centerCard);
            _centerCard.BringToFront();
        }
        // 主页在窗口框架建立后才装入内容；立即应用与当前铜框几何一致的内沿 Region。
        UpdateFrameGeometry();
        // 拖动途中也可能完成连接。显示状态一变就撤下纸缘，让原生画面或抽屉完整露出。
        _centerCard.VisibleChanged += (_, _) =>
        {
            FinishFrameChange();
        };
        _drawerMotion.Tick += AdvanceDrawer;
        mainContainer.Resize += (_, _) => PositionSettingsDrawer();
    }

    /// <summary>将会话检查和操作居中排在整张纸面上，保持中文字段和值便于扫读的行宽。</summary>
    private Panel BuildCenterCard()
    {
        if (_accountHome) return BuildAccountShell();
        // 纸页自己绘制整张背景。透明底只用于中央小表，拖动时无需逐层回调父窗口重画整页。
        PaperSurface container = new() { Margin = Padding.Empty, AutoScroll = true };
        _homePaper = container;
        PaperScrollPage viewport = new(container) { BackColor = container.BackColor };
        PaperSurface.BufferedTable card = new()
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left, Margin = Padding.Empty, BackColor = Color.Transparent,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 3,
        };
        // 先装好所有行再测量，避免每增加一个状态标签都让整表重新选取列宽。
        card.SuspendLayout();
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < card.RowCount; row++)
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        viewport.SetPageContent(card);
        Label title = new()
        {
            Text = UiText.ChildSignIn,
            Font = _titleFont,
            ForeColor = TextOnLight,
            AutoSize = true,
            Anchor = AnchorStyles.None,
        };
        card.Controls.Add(title, 0, 0);

        BuildCheckRows(container);

        // 主连接按钮
        BuildAccountHome(card);
        _connectButton = new PaperCommandButton
        {
            Text = UiText.Connect,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(138, 38),
            Margin = new Padding(0, 0, 8, 0),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Font = _sectionFont,
            FaceColor = Color.FromArgb(79, 64, 53),
            ForeColor = Color.FromArgb(252, 240, 212),
        };
        _connectButton.FlatAppearance.BorderSize = 0;
        _connectButton.Click += ConnectPreview;
        FlowLayoutPanel commands = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.None, Margin = Padding.Empty,
            WrapContents = false, BackColor = Color.Transparent };
        commands.Controls.Add(_connectButton);
        _homeSignOut = MakePaperCommand(UiText.SignOutChild, LogoffChildSession);
        _homeSignOut.ForeColor = StatusErr;
        _homeSignOut.AccessibleName = UiText.SignOutAction;
        _homeSignOut.Visible = _homeSignOut.Enabled = false;
        commands.Controls.Add(_homeSignOut);
        _homeSettings = MakePaperCommand(UiText.Advanced, ToggleSettings);
        commands.Controls.Add(_homeSettings);
        card.Controls.Add(commands, 0, card.RowCount - 1);
        card.ResumeLayout(true);
        ConfigureHomeLayout(container, card, title, commands);
        return viewport;
    }

    /// <summary>两种首页使用同一套八项检查、状态来源和修复操作。</summary>
    private void BuildCheckRows(PaperSurface container)
    {
        const int checkCount = 8;
        // 一次切换整个检查区，避免折叠时逐个移动、隐藏或重新创建每个单元格。
        _checkRows = new PaperSurface.CheckTable(container)
        {
            ColumnCount = 3, RowCount = checkCount, Margin = Padding.Empty,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
        };
        _checkRows.SuspendLayout();
        _checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _checkRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < checkCount; row++) _checkRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _enableChildButton = MakeCheckAction(UiText.EnableChild, EnableChildSessions);
        _configureCredentialsButton = MakeCheckAction(UiText.ConfigureCredentials, ManageCredentials);
        _editionIndicator = new EditionIndicator(_labelFont, _drawerArrowFont);
        (_, _systemText) = AddCheckRow(_checkRows, 0, UiText.Os, statusIcon: _editionIndicator);
        _systemText.Text = UiText.Loading;
        (_privilegeIcon, _privilegeText) = AddCheckRow(_checkRows, 1, UiText.AccessLevel);
        (_checkCapabilityIcon, _checkCapabilityText) = AddCheckRow(_checkRows, 2, UiText.ChildSessions, _enableChildButton);
        (_checkRdpIcon, _checkRdpText) = AddCheckRow(_checkRows, 3, UiText.RemoteDesktop);
        (_checkParentIcon, _checkParentText) = AddCheckRow(_checkRows, 4, UiText.MainDesktop);
        (_childSessionIcon, _childSessionText) = AddCheckRow(_checkRows, 5, UiText.CurrentChild);
        (_connectionIcon, _connectionText) = AddCheckRow(_checkRows, 6, UiText.RdpConnection);
        (_checkCredentialIcon, _checkCredentialText) = AddCheckRow(_checkRows, 7, UiText.Credentials, _configureCredentialsButton);

        _checkRows.ResumeLayout(false);
    }

    /// <summary>构造由状态色标、字段名和右对齐动态值组成的一行。</summary>
    private (Label Icon, Label Value) AddCheckRow(TableLayoutPanel table, int row, string caption, Button? action = null,
        EditionIndicator? statusIcon = null)
    {
        Label icon = (Label?)statusIcon ?? new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty, Font = _labelFont };
        icon.AutoSize = true;
        Label label = new() { AutoSize = true, Text = caption, Font = _sectionFont, ForeColor = TextMuted,
            Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft };
        Label value = new() { AccessibleName = caption + UiText.StatusSuffix, AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Font = _bodyFont, ForeColor = TextOnLight };
        icon.BackColor = label.BackColor = value.BackColor = Color.Transparent;
        statusIcon?.BindHover(label);
        statusIcon?.BindHover(value);
        table.Controls.Add(icon, 0, row);
        table.Controls.Add(label, 1, row);
        if (action is null)
        {
            table.Controls.Add(value, 2, row);
        }
        else
        {
            // 隐藏已完成项目的按钮时自动收回末列，让结果文字仍与其余行的右缘对齐。
            TableLayoutPanel trailing = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent, ColumnCount = 2, RowCount = 1 };
            trailing.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            trailing.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            trailing.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            trailing.Controls.Add(value, 0, 0);
            trailing.Controls.Add(action, 1, 0);
            table.Controls.Add(trailing, 2, row);
        }
        return (icon, value);
    }

    /// <summary>建立检查项右端的轻量操作按钮。具体检查给出结果后才显示相应入口。</summary>
    private Button MakeCheckAction(string caption, EventHandler click)
    {
        PaperCommandButton button = new()
        {
            Text = caption, Font = _labelFont, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(100, 28),
            Anchor = AnchorStyles.Right, Margin = new Padding(9, 0, 3, 0), Visible = false,
            FaceColor = Color.FromArgb(230, 218, 192), ForeColor = PaperFieldSurface.Ink,
        };
        button.Click += click;
        return button;
    }

    /// <summary>创建可用键盘操作的次级纸面按钮，用于设置、返回和凭据入口。</summary>
    private Button MakePaperCommand(string text, EventHandler action)
    {
        PaperCommandButton button = new()
        {
            Text = text, Font = _bodyFont, ForeColor = TextMuted,
            FlatStyle = FlatStyle.Flat, BackColor = Color.Transparent,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(112, 38), Margin = Padding.Empty,
        };
        button.FlatAppearance.MouseOverBackColor = PaperFieldSurface.Hover;
        button.Click += action;
        return button;
    }

    /// <summary>在纸面设置栏中建立实际的分辨率、缩放、比例与声音控件。</summary>
    private Panel BuildCompactSettingsPanel(SettingsList? input = null)
    {
        SettingsList p = new();

        // 分辨率
        _resolutionSelector = new PaperComboBox(UiText.RemoteResolution)
        {
            Font = _bodyFont,
        };
        _resolutionSelector.Items.AddRange(
            RemoteDesktopResolution.Common
                .Select(r => (object)new ResolutionOption(r.ToString(), r))
                .Append(new ResolutionOption(UiText.Custom, null))
                .ToArray());
        p.AddRow(_resolutionSelector);

        _customWidthSelector = CreateDimensionInput();
        _customHeightSelector = CreateDimensionInput();
        p.AddRow(new SettingsInputRow(UiText.Width, _customWidthSelector, _bodyFont) { Visible = false });
        p.AddRow(new SettingsInputRow(UiText.Height, _customHeightSelector, _bodyFont) { Visible = false });

        // 缩放
        _scalingModeSelector = new PaperComboBox(UiText.Scaling)
        {
            Font = _bodyFont,
        };
        _scalingModeSelector.Items.AddRange(
        [
            new ScalingModeOption(UiText.FitWindow,    PreviewScalingMode.Adaptive),
            new ScalingModeOption(UiText.ActualSize, PreviewScalingMode.OneToOne),
        ]);
        p.AddRow(_scalingModeSelector);

        _preserveAspectRatioToggle = new SettingsSwitch(UiText.KeepAspect, _bodyFont) { Checked = true };
        p.AddRow(_preserveAspectRatioToggle);

        _muteAudioToggle = new SettingsSwitch(UiText.Mute, _bodyFont,
            new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.Mute, UiText.MuteTip));
        p.AddRow(_muteAudioToggle);
        var clipboard = new SettingsSwitch(UiText.ShareClipboard, _bodyFont,
            new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.ShareClipboard, UiText.ClipboardTip));
        input ??= p;
        input.AddRow(clipboard);
        _sharing = new(_previewPanel.PreviewControl, _previewPreferences, _muteAudioToggle, clipboard,
            (message, level) => AppendLog(message, level));
        var mouseInfo = new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.GameMouseHelp,
            UiText.FrameGeneration);
        _relativeMouseToggle = new SettingsSwitch(UiText.GameMouse, _bodyFont, mouseInfo)
            { Checked = _previewPreferences.GameMouse };
        _commandHints.SetToolTip(_relativeMouseToggle, UiText.MouseTip);
        _relativeMouseToggle.CheckedChanged += ChangeRelativeMouse;
        input.AddRow(_relativeMouseToggle);

        // 注册变更事件
        _resolutionSelector.ConfirmedItemChanged += ChangeDisplaySettings;
        _scalingModeSelector.ConfirmedItemChanged += ChangeDisplaySettings;
        _preserveAspectRatioToggle.CheckedChanged  += ChangeDisplaySettings;

        SynchronizeDisplaySettingsControls(_previewPanel.Settings, _previewPreferences.CustomResolution);
        return p;
    }

    /// <summary>开关和快捷键共用一次保存。连接前的选择在子会话核验后执行。</summary>
    private void ChangeRelativeMouse(object? sender, EventArgs e)
    {
        bool enabled = _relativeMouseToggle!.Checked;
        if (!enabled) _mouseFeedback = null;
        if (!_connectionPreferences.SaveGameMouse(enabled))
            AppendLog(UiText.MouseSaveError, LogLevel.Warning);
        SyncGameMouse();
    }

    /// <summary>把显示设置、静音和活动日志放在一处，首页和预览共用一个抽屉实例。</summary>
    private Panel BuildSettingsDrawer()
    {
        Panel drawer = new()
        {
            BackColor = SettingsPlacement.WingPaper,
        };
        DrawerMetrics.Bind(drawer, () => drawer.Padding = DrawerMetrics.Space(drawer, 18, drawer.Parent is SettingsWing ? 18 : 8, 18, 12));
        TableLayoutPanel layout = new()
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var logArea = new RowStyle(SizeType.Absolute);
        layout.RowStyles.Add(logArea);
        drawer.Controls.Add(layout);
        // 左右保留相同的导航宽度。返回键显隐时，标题的中心始终与侧栏中心重合。
        TableLayoutPanel heading = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3, RowCount = 1 };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        _drawerBack = new PaperCommandButton
        {
            Text = "\uE72B", Font = _drawerArrowFont, AccessibleName = UiText.BackAdvanced,
            Circular = true, ForeColor = TextMuted, Anchor = AnchorStyles.Left,
            Margin = Padding.Empty, Visible = false,
        };
        _drawerBack.Click += (_, _) => NavigateBack();
        _commandHints.SetToolTip(_drawerBack, UiText.BackAdvanced);
        heading.Controls.Add(_drawerBack, 0, 0);
        _drawerTitle = new Label { Text = _accountHome ? UiText.HomeSettingsTitle : UiText.Advanced, Font = _drawerTitleFont, ForeColor = TextOnLight, AutoSize = true,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty };
        _drawerTitle.Paint += (sender, e) => { if (_drawerChild == null) PaintHeadingStars(sender, e); };
        DrawerMetrics.Bind(heading, () =>
        {
            int side = heading.LogicalToDeviceUnits(44);
            heading.ColumnStyles[0].Width = heading.ColumnStyles[2].Width = side;
            heading.MinimumSize = new Size(0, heading.LogicalToDeviceUnits(48));
            _drawerBack.Size = heading.LogicalToDeviceUnits(new Size(38, 38));
        });
        heading.Controls.Add(_drawerTitle, 1, 0);
        _accountHelp = AccountHelp();
        _accountHelp.Visible = false;
        heading.Controls.Add(_accountHelp, 2, 0);
        layout.Controls.Add(heading, 0, 0);
        _drawerPages = new SettingsPageHost(SettingsDensity.Compact) { Dock = DockStyle.Fill };
        DrawerMetrics.Margin(_drawerPages, 0, 7, 0, 8);
        PaperScrollPage overview = new();
        _overview = overview;
        TableLayoutPanel options = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty };
        // 分组全部就位后统一计算说明文字的换行和滚动范围。
        options.SuspendLayout();
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        overview.SetPageContent(options);
        _drawerPages.Controls.Add(_overview);
        // 两个入口沿用系统菜单的状态与处理函数，注销前仍展示目标编号和默认取消的确认框。
        TableLayoutPanel session = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
            Margin = Padding.Empty, Visible = false };
        session.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        DrawerMetrics.Margin(session, 0, 0, 0, SectionGap);
        _sessionCommands = session;
        session.Controls.Add(SectionHeading(UiText.CurrentSession, compact: true));
        SettingsList commands = new();
        commands.AddRow(CreateWatchSwitch());
        if (_accountHome)
        {
            _assistantRow = new SettingsActionRow(UiText.ShowAssistant, _bodyFont, (_, _) =>
            {
                if (!_restricted && AssistantEnabled && _desktopReady) _assistant?.RequestOpen();
            }) { Enabled = false };
            commands.AddRow(_assistantRow);
        }
        _disconnectCommand = new SettingsActionRow(UiText.Disconnect, _bodyFont, DisconnectPreview);
        _logoffCommand = new SettingsActionRow(UiText.SignOutAction, _bodyFont, LogoffChildSession);
        _logoffCommand.ForeColor = Color.FromArgb(137, 65, 52);
        commands.AddRow(_disconnectCommand);
        commands.AddRow(_logoffCommand);
        session.Controls.Add(commands);
        options.Controls.Add(session);
        if (_accountHome)
        {
            BuildLiveOptions(options);
            options.ResumeLayout(true);
            layout.Controls.Add(_drawerPages, 0, 1);
            return drawer;
        }
        _boundaryNotice = SettingsCaption.Footnote(UiText.CrossUnavailable, _labelFont);
        _boundaryNotice.Visible = false;
        options.Controls.Add(_boundaryNotice);
        options.Controls.Add(SectionHeading(UiText.DisplayAudio, compact: true));
        options.Controls.Add(BuildCompactSettingsPanel());
        options.Controls.Add(SettingsCaption.Footnote(
            UiText.DisplayHint, _labelFont));
        options.Controls.Add(SectionHeading(UiText.ChildSignIn));
        SettingsList account = new() { ColumnCount = 2 };
        account.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _credentialsRow = new SettingsActionRow(UiText.Credentials, _bodyFont, ManageCredentials, disclosure: true);
        account.AddRow(_credentialsRow);
        account.SetColumnSpan(_credentialsRow, 2);
        _startupInventoryRow = new SettingsActionRow(UiText.StartupApps, _bodyFont, OpenStartupInventory, disclosure: true) { Enabled = false };
        account.AddRow(_startupInventoryRow);
        // 警示和入口是同一行的独立控件，入口禁用后仍可悬停或用键盘打开说明。
        _startupPrivilegeWarning = PaperInfoButton.PrivilegeWarning(_drawerArrowFont, _labelFont, UiText.StartupAccess, AdministratorPrivilegeHint);
        account.Controls.Add(_startupPrivilegeWarning, 1, account.GetRow(_startupInventoryRow));
        _workspaceRow = new SettingsActionRow(UiText.Workspace, _bodyFont, OpenWorkspacePage, disclosure: true);
        account.AddRow(_workspaceRow);
        account.SetColumnSpan(_workspaceRow, 2);
        options.Controls.Add(account);
        options.Controls.Add(SectionHeading(Program.DisplayName));
        AddStartupPermissionSetting(options);
        SettingsList preferences = new(topGap: SectionGap);
        preferences.AddRow(BuildLanguageSelector());
        preferences.AddRow(CreatePreferenceEntry(UiText.GlobalShortcuts, AddSettingsHotkey));
        preferences.AddRow(CreatePreferenceEntry(UiText.RemoteAccess, AddRemoteSettings));
        preferences.AddRow(CreatePreferenceEntry(UiText.Assistant, AddAssistantSettings));
        preferences.AddRow(CreatePreferenceEntry(UiText.Appearance, AddDecorationSettings));
        options.Controls.Add(preferences);
        AddUpdateSettings(options);
        options.ResumeLayout(true);
        layout.Controls.Add(_drawerPages, 0, 1);
        layout.Controls.Add(new ActivityLogHeading(SectionHeading(UiText.ActivityLog, compact: true),
            new ActivityLogInfoButton(_drawerArrowFont, _labelFont, _activityLog.OpenDirectory)), 0, 2);
        _eventLog = new ActivityLogView
        {
            AccessibleName = UiText.ActivityLog, Dock = DockStyle.Fill, Margin = Padding.Empty,
            Font = _labelFont,
        };
        layout.Controls.Add(new PaperTextFrame(_eventLog), 0, 3);
        // 高窗口保留完整日志框；矮窗口最多分配四分之一给日志正文，让中间设置列表可以滚动。
        void SizeLogArea() => logArea.Height = Math.Min(layout.LogicalToDeviceUnits(136), layout.ClientSize.Height / 4);
        DrawerMetrics.Bind(layout, SizeLogArea);
        layout.SizeChanged += (_, _) => SizeLogArea();
        return drawer;
    }

    private const int SectionGap = 12;

    /// <summary>在相邻设置组之间增加留白。页首、固定日志及自带外间距的组合标题使用紧凑上边距。</summary>
    private Label SectionHeading(string text, bool compact = false, int bottomGap = 8)
    {
        SectionHeadingCaption caption = new(text, _sectionFont) { ForeColor = TextOnLight };
        DrawerMetrics.Margin(caption, 0, compact ? 4 : 4 + SectionGap, 0, bottomGap);
        return caption;
    }

    /// <summary>为本窗口的非交互表面绑定点击行为。点纸面、标题或字段名时，结束输入并保留草稿。</summary>
    private void BindBackgroundClicks(Control surface)
    {
        if (surface == _previewPanel || surface is not (Panel or Label or Form)) return;
        surface.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ReleaseFieldFocus();
        };
        foreach (Control child in surface.Controls) BindBackgroundClicks(child);
    }

    /// <summary>只释放设置输入行的编辑焦点，文本框和数字框随后都可通过点击或 Tab 再次进入。</summary>
    internal void ReleaseFieldFocus()
    {
        Form host = DialogHost;
        for (Control? current = host.ActiveControl; current != null; current = current.Parent)
        {
            if (current is not SettingsInputRow) continue;
            host.ActiveControl = null;
            return;
        }
    }

    /// <summary>优先使用已保存的凭据。需要配置时转到高级设置的登录凭据页，由用户另行发起连接。</summary>
    private void ConnectPreview(object? sender, EventArgs e)
    {
        if (CurrentProgress != null || (_drawerChild is InlineCredentialEditor && _credentialCheck.IsChecking)) return;
        try
        {
            RequireDisplayedAccount();
            using WindowsChildSessionCredentials? saved = _accounts.Check(SelectedStore.Read());
            if (saved is null)
            {
                if (_accounts.Separate) { ManageCredentials(sender, e); return; }
                switch (_credentialGuide.Choose(_askLoginMethod, message => AppendLog(message, LogLevel.Warning)))
                {
                    case CredentialChoice.Configure:
                        ManageCredentials(sender, e);
                        break;
                    case CredentialChoice.Direct:
                        StartPreviewConnection(null, UiText.CurrentUser);
                        break;
                }
                return;
            }
            StartPreviewConnection(saved, UiText.SavedCredentials);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.ConnectError, ex);
            RefreshSessionStatus();
        }
    }

    /// <summary>先完成侧栏收起和首页重绘，再调用 RDP。错误由主窗口呈现，此时凭据编辑页已释放。</summary>
    private void StartPreviewConnection(WindowsChildSessionCredentials? credentials, string loginMethod, bool once = false)
    {
        RequireDisplayedAccount();
        _accounts.Check(credentials);
        if (_accountHome)
        {
            if (!ConfirmHomeAccess()) return;
            RequireDisplayedAccount();
            _homeFailure = null;
            _homeAttempt = true;
            GoHome(HomePage.Desktop);
        }
        _singleUseLogin = once;
        _connectingAccount = _accounts.Selected;
        _expectedSession = _accounts.Existing;
        _awaitingReconnect = false;
        if (_drawerOpen || _drawerMotion.Enabled)
        {
            SetDrawerOpen(false, animate: false);
            _workspace?.Update();
        }
        try
        {
            AppendLog(string.Format(UiText.PreparingConnection, loginMethod, _previewPanel.Settings.Resolution));
            if (AssistantEnabled) _assistant?.RequestOpen();
            if (!PrepareRemoteControl(credentials != null))
            {
                _sharing.Prepare();
                _requestPreviewConnection(credentials);
            }
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            CancelRemoteControl();
            ShowError(UiText.ConnectError, ex);
        }
        RefreshSessionStatus();
    }

    /// <summary>首页、连接提醒与设置行共用此入口。页面已经打开时保留用户正在填写的草稿。</summary>
    private void ManageCredentials(object? sender, EventArgs e)
    {
        try
        {
            RequireDisplayedAccount();
            if (_drawerChild is InlineCredentialEditor { Visible: true }) return;
            _credentialsFromHome = sender != _credentialsRow;
            OpenCredentialPage(SelectedStore.HasSavedCredentials());
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.ManageCredentialsError, ex);
        }
    }

    /// <summary>在设置侧栏管理当前用户的凭据，保存成功后返回打开凭据的页面。</summary>
    private void OpenCredentialPage(bool hasSavedCredentials)
    {
        if (_settingsDrawer is null || _drawerPages is null) return;
        if (!_accountHome && !_drawerOpen) SetDrawerOpen(true, animate: false);
        var target = _accounts.Selected;
        var original = _accounts.Existing;
        void VerifyOwner()
        {
            ReadAccounts();
            _accounts.Require(target, original);
        }
        var editor = new InlineCredentialEditor(_bodyFont, _labelFont, hasSavedCredentials, _credentialCheck,
            credentials =>
            {
                VerifyOwner();
                SelectedStore.Save(_accounts.Check(credentials)!);
                RefreshCredentialCheck();
                AppendLog(UiText.SavedLocallyUpdated);
                NavigateBack();
                RefreshSessionStatus();
            }, () =>
            {
                VerifyOwner();
                SelectedStore.Delete();
                RefreshCredentialCheck();
                AppendLog(UiText.DeletedLocally, LogLevel.Warning);
            }, target, _accounts.Separate, credentials =>
            {
                VerifyOwner();
                StartPreviewConnection(credentials, UiText.ConnectOnce, once: true);
            }, credentials =>
            {
                VerifyOwner();
                _accounts.Check(credentials);
            }, _accountHome ? null : AccountOptions(), retained: _accounts.HasSession,
            deleteAccount: !_accountHome && _accounts.Separate && !_accounts.HasSession && _accounts.Administrator is bool admin
                ? () => DeleteAccount(target, admin) : null,
            loginHeading: _accountHome ? SectionHeading(UiText.Credentials, compact: true) : null,
            management: _accountHome ? BuildManagement(target) : null);
        ShowDrawerPage(_credentialsRow!, editor);
        BindBackgroundClicks(editor);
    }

    /// <summary>取消自动重连，只断开预览，保留子会话和其中的程序。</summary>
    private void DisconnectPreview(object? sender, EventArgs e)
    {
        if (!_canDisconnect) return;
        _homeAttempt = false;
        _awaitingReconnect = false;
        var preview = _previewPanel.PreviewControl;
        // 取消交接时只执行用户的断开请求，不重复结束 UU 刚启动的新串流。
        SessionId? restore = CurrentProgress == null && preview.LoginCompleted ? preview.VerifiedConnectionTarget : null;
        CancelRemoteControl();
        _recovery.Cancel();
        try
        {
            if (preview.GetConnectionState() != RdpPreviewConnectionState.Disconnected)
            {
                AppendLog(UiText.RequestDisconnect);
                preview.DisconnectPreview();
            }
            RestoreAfterDisconnect(restore);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.RdpDisconnectError, ex);
        }
        RefreshSessionStatus();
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
            _awaitingReconnect = false;
            CancelRemoteControl();
            _recovery.Cancel();
            SignOutVerified(account, child.Id);
            NavigateBack();
            AppendLog(string.Format(UiText.SignOutAccepted, child.Id.Value), LogLevel.Warning);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.SignOutError, ex);
        }
        RefreshSessionStatus();
    }

    // ── 操作：显示设置 ───────────────────────────────────────────────────
    /// <summary>建立右对齐的像素输入框。用户可逐位输入或粘贴，回车或离开时才校验并应用。</summary>
    private TextBox CreateDimensionInput()
    {
        TextBox field = new() { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right, ImeMode = ImeMode.Disable };
        field.Leave += CommitDimension;
        field.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            CommitDimension(field, EventArgs.Empty);
        };
        return field;
    }

    /// <summary>校验单边像素值。非法输入恢复当前生效的尺寸，并在该字段提示允许的范围。</summary>
    private void CommitDimension(object? sender, EventArgs e)
    {
        if (_synchronizingDisplaySettings || sender is not TextBox field ||
            _resolutionSelector?.ConfirmedItem is not ResolutionOption { Resolution: null }) return;
        RemoteDesktopResolution current = _previewPanel.Settings.Resolution;
        int active = field == _customWidthSelector ? current.Width : current.Height;
        if (!int.TryParse(field.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pixels) ||
            pixels is < 200 or > 8192)
        {
            field.Text = active.ToString(CultureInfo.InvariantCulture);
            if (field.Visible) _commandHints.Show(UiText.DimensionRange, field, 0, field.Height, 2400);
            return;
        }
        field.Text = pixels.ToString(CultureInfo.InvariantCulture);
        if (pixels != active) ChangeDisplaySettings(field, EventArgs.Empty);
    }

    /// <summary>应用分辨率、缩放或宽高比。自定义行只提交当前字段，另一边沿用生效值。</summary>
    private void ChangeDisplaySettings(object? sender, EventArgs e)
    {
        if (_synchronizingDisplaySettings
            || _resolutionSelector?.ConfirmedItem is not ResolutionOption resOpt
            || _scalingModeSelector?.ConfirmedItem is not ScalingModeOption scaleOpt)
            return;
        try
        {
            RemoteDesktopResolution resolution = resOpt.Resolution ??
                (sender == _resolutionSelector ? _connectionPreferences.LastCustomResolution : null) ??
                _previewPanel.Settings.Resolution;
            if (sender is TextBox field)
            {
                int pixels = int.Parse(field.Text, CultureInfo.InvariantCulture);
                resolution = field == _customWidthSelector ? new(pixels, resolution.Height) : new(resolution.Width, pixels);
            }
            ChildSessionPreviewSettings settings = new(
                resolution, scaleOpt.Mode, _preserveAspectRatioToggle?.Checked ?? true);
            _previewPanel.SetSettings(settings);
            if (!_connectionPreferences.SaveDisplay(settings, resOpt.Resolution is null))
                AppendLog(UiText.DisplayNotSaved, LogLevel.Warning);
            SynchronizeDisplaySettingsControls(settings, keepCustomResolution: resOpt.Resolution is null);
            AppendLog(string.Format(UiText.DisplaySettings, settings.Resolution, (settings.ScalingMode == PreviewScalingMode.OneToOne ? "1:1" : UiText.FitWindow), (settings.PreserveAspectRatio ? UiText.FitAspect : UiText.Fill)));
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            SynchronizeDisplaySettingsControls(_previewPanel.Settings, _connectionPreferences.CustomResolution);
            ShowError(UiText.DisplayChangeError, ex);
        }
        UpdateSettingsAvailability(_previewPanel.PreviewControl.GetConnectionState());
    }

    /// <summary>按控件已接受的参数回填显示选项，暂时屏蔽变更事件并保留显式自定义模式。</summary>
    private void SynchronizeDisplaySettingsControls(
        ChildSessionPreviewSettings settings, bool keepCustomResolution = false)
    {
        if (_resolutionSelector == null || _scalingModeSelector == null) return;
        _synchronizingDisplaySettings = true;
        try
        {
            ResolutionOption? match = _resolutionSelector.Items.OfType<ResolutionOption>()
                .FirstOrDefault(o => o.Resolution == settings.Resolution);
            _resolutionSelector.SelectedItem = match is not null && !keepCustomResolution
                ? match
                : _resolutionSelector.Items.OfType<ResolutionOption>().Single(o => o.Resolution is null);
            if (_customWidthSelector != null) _customWidthSelector.Text = settings.Resolution.Width.ToString(CultureInfo.InvariantCulture);
            if (_customHeightSelector != null) _customHeightSelector.Text = settings.Resolution.Height.ToString(CultureInfo.InvariantCulture);
            _scalingModeSelector.SelectedItem = _scalingModeSelector.Items
                .OfType<ScalingModeOption>().Single(o => o.Mode == settings.ScalingMode);
            if (_preserveAspectRatioToggle != null)
                _preserveAspectRatioToggle.Checked = settings.PreserveAspectRatio;
        }
        finally { _synchronizingDisplaySettings = false; }
    }

    /// <summary>根据连接阶段更新可编辑性。自定义尺寸按整行显示或隐藏，使相邻分隔线随之收合。</summary>
    private void UpdateSettingsAvailability(RdpPreviewConnectionState state)
    {
        bool disconnected   = state == RdpPreviewConnectionState.Disconnected && CurrentProgress == null && !(_accountHome && _accounts.HasSession);
        bool canChangeScale = state != RdpPreviewConnectionState.Connecting;
        bool isCustom       = _resolutionSelector?.ConfirmedItem is ResolutionOption { Resolution: null };

        if (_resolutionSelector   != null) _resolutionSelector.Enabled  = disconnected;
        if (_customWidthSelector?.Parent is Control widthRow) { widthRow.Enabled = disconnected; widthRow.Visible = isCustom; }
        if (_customHeightSelector?.Parent is Control heightRow) { heightRow.Enabled = disconnected; heightRow.Visible = isCustom; }
        if (_scalingModeSelector  != null) _scalingModeSelector.Enabled  = canChangeScale;
        if (_preserveAspectRatioToggle != null)
            _preserveAspectRatioToggle.Enabled = canChangeScale &&
                _scalingModeSelector?.ConfirmedItem is ScalingModeOption { Mode: PreviewScalingMode.Adaptive };
    }

    /// <summary>定期读取会话状态，避免把传输层连接误认为已登录。</summary>
    private void ConfigureRefreshTimer()
    {
        _refreshTimer.Interval = 500;
        _refreshTimer.Tick += (_, _) => RefreshSessionStatus();
        _refreshTimer.Start();
    }

    /// <summary>刷新环境检查和当前会话的操作权限。会话查询失败时收回原来的就绪提示。</summary>
    private void RefreshSessionStatus()
    {
        if (_refreshInProgress || _confirmingClose || IsDisposed) return;
        _refreshInProgress = true;
        bool? capability = null;
        RdpPreviewConnectionState? observedConnection = null;
        bool childWasRead = false;
        try
        {
            // 先取得本窗口的连接状态。即使随后 Windows 拒绝查询子会话，也能展示这个结果。
            RdpPreviewConnectionState prev = _rdpPrepared ? _previewPanel.PreviewControl.GetConnectionState()
                : RdpPreviewConnectionState.Disconnected;
            observedConnection = prev;
            RefreshLocalRdpCheck();
            bool enabled = _sessionInspector.IsChildSessionsEnabled();
            capability = enabled;
            UpdateCapabilityCheck(enabled);
            SessionSnapshot parent         = _sessionInspector.GetCurrentSession();
            SessionSnapshot? child         = _sessionInspector.TryGetChildSession();
            childWasRead = true;
            _accounts.Refresh(parent, child);
            bool disconnected = prev == RdpPreviewConnectionState.Disconnected;
            if (disconnected && !_remoteControl.Active) _singleUseLogin = false;
            if (!disconnected && child is { IsDesktopReady: true })
                _accounts.Require(_connectingAccount ?? throw new InvalidOperationException(UiText.OwnerMismatch), _expectedSession ?? child.Id);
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

            // 按钮可用性

            // 子会话核验
            SessionId? verifiedTarget = null;
            string? verificationMessage = null;
            if (prev == RdpPreviewConnectionState.Connected)
            {
                try
                {
                    SessionSnapshot verifiedChild = _previewPanel.PreviewControl.VerifyConnectedChildSession();
                    _accounts.Require(_connectingAccount ?? throw new InvalidOperationException(UiText.OwnerMismatch), _expectedSession ?? verifiedChild.Id);
                    _expectedSession ??= verifiedChild.Id;
                    string msg = string.Format(UiText.TargetVerified, verifiedChild.Id);
                    if (!string.Equals(_lastVerifiedChild, msg, StringComparison.Ordinal))
                    {
                        AppendLog(msg);
                        _lastVerifiedChild = msg;
                    }
                    verifiedTarget = verifiedChild.Id;
                    _lastTransientStatus = string.Empty;
                }
                catch (InvalidOperationException ex)
                {
                    verificationMessage = ex.Message;
                    AppendTransientStatus(_previewPanel.IsPresentingChildSignIn
                        ? (_childNeedsUnlock ? UiText.UnlockRemote : UiText.WaitingForWindows)
                        : ex.Message);
                }
            }
            else
            {
                _lastVerifiedChild   = string.Empty;
                _lastTransientStatus = string.Empty;
            }

            bool verified = verifiedTarget.HasValue;
            ObserveRemoteControl(parent, verifiedTarget);
            SyncAssistant(child, verifiedTarget);
            if (!_accountHome && _connectButton != null)
                _connectButton.Enabled = _accounts.Problem == null && ConnectionEnvironmentReady && disconnected && !_remoteControl.Active;
            UpdateSettingsAvailability(prev);
            if (_registeredForSessions && ParentRecoveryEnabled)
                _recovery.Observe(parent, verifiedTarget);

            // 告知面板当前状态，让它控制 AxHost 可用性和空状态遮罩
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
            if (!_restricted) ApplyAccountBoundary(true);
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

    /// <summary>同时更新色标和状态文字，使判断结果不只依赖颜色。</summary>
    private static void UpdateCheckItem(Label? icon, Label? text, CheckResult result, string label)
    {
        if (icon == null || text == null) return;
        icon.Tag = result;
        (icon.Text, icon.ForeColor) = result switch
        {
            CheckResult.Ok      => ("✓", Color.FromArgb(100, 140, 108)),
            CheckResult.Error   => ("✗", Color.FromArgb(150, 80, 72)),
            CheckResult.Warn    => ("!", Color.FromArgb(185, 124, 26)),
            _                   => ("○", Color.FromArgb(168, 144, 108)),
        };
        text.Text = label;
    }

    private enum CheckResult { Pending, Ok, Warn, Error }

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
        _rdpCaption = $"{Program.DisplayName} — {account}{status}";
        if (_accountHome)
        {
            Text = Program.DisplayName;
            if (_previewHost != null) _previewHost.Text = _rdpCaption;
        }
        else Text = _rdpCaption;
    }

    /// <summary>在 ActiveX 开始拆除原画面前先绘制进度，避免第一轮状态轮询前露出空白。</summary>
    private void BeginReconnect()
    {
        if (CurrentProgress is not { ReconnectDetail: { } detail } progress) return;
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
            _previewDismissed = false;
            ShowSessionWindow();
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
        _rdpCaption = $"{Program.DisplayName} — {status}";
        if (_accountHome)
        {
            Text = Program.DisplayName;
            if (_previewHost != null) _previewHost.Text = _rdpCaption;
        }
        else Text = _rdpCaption;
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
        bool showDesktop = state == RdpPreviewConnectionState.Connected && _previewPanel.PreviewControl.Enabled &&
            !_previewPanel.PreviewControl.DisconnectPending;
        SyncWatchMode(showDesktop);
        if (_relativeMouseToggle != null)
            _relativeMouseToggle.Enabled = !_restricted && !_watchGuard && ((state == RdpPreviewConnectionState.Disconnected && !reconnecting) ||
                (showDesktop && _previewPanel.PreviewControl.LoginCompleted));
        if (!showDesktop) _gameMouse.Stop();
        else SyncGameMouse();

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

    /// <summary>只在核验提示发生变化时写入日志，避免每轮查询重复刷屏。</summary>
    private void AppendTransientStatus(string message)
    {
        string s = string.Format(UiText.WaitingVerification, message);
        if (!string.Equals(_lastTransientStatus, s, StringComparison.Ordinal))
        {
            AppendLog(s, LogLevel.Warning);
            _lastTransientStatus = s;
        }
    }

    /// <summary>将控件回调写入活动日志，保留两次状态轮询之间发生的登录和断开事件。</summary>
    private void OnRdpNotice(RdpPreviewNotice notice)
    {
        if (notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError)
        {
            _checkUuAfterLogin = false;
            _childShortcut.Stop();
            _gameMouse.Stop();
            SyncWatchMode(false);
        }
        var (message, level) = RdpActivityLog.Describe(notice);
        if (_homeAttempt && notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError or RdpPreviewEvent.LoginComplete)
        {
            _homeAttempt = false;
            if (notice.Kind != RdpPreviewEvent.LoginComplete)
                _homeFailure = notice is { Kind: RdpPreviewEvent.Disconnected, Code: 4, ExtendedCode: 0 } && _accounts.Separate
                    ? UiText.HomeDenied : UiText.HomeFailure;
        }
        AppendLog(message, level);
    }

    /// <summary>在日志面板就绪后将窗口事件交给本次运行的活动日志。</summary>
    internal void AppendLog(string message, LogLevel level = LogLevel.Info)
    {
        if (_eventLog != null && !Disposing && !IsDisposed) _activityLog.Append(message, level);
    }

    /// <summary>按严重程度选择纸面主题颜色，交给日志控件维护可复制的最近记录。</summary>
    private void AppendLogLine(string line, LogLevel level)
    {
        Color ink = level switch
        {
            LogLevel.Warning => Color.FromArgb(131, 81, 16),
            LogLevel.Error => Color.FromArgb(153, 46, 40),
            _ => Color.FromArgb(43, 86, 86),
        };
        if (_accountHome)
        {
            if (_homeLog.Count == ActivityLogStore.VisibleEntries)
            {
                var old = _homeLog.Dequeue();
                if (old.Level == _logChoice)
                {
                    _eventLog!.ResetEntries();
                    foreach (var item in _homeLog) if (item.Level == _logChoice) _eventLog.AppendEntry(item.Text, item.Color);
                }
            }
            _homeLog.Enqueue((line, level, ink));
            if (_logChoice != null && level != _logChoice) return;
        }
        _eventLog?.AppendEntry(line, ink);
    }

    /// <summary>将操作失败记录为错误，并在发起操作的窗口显示原因。</summary>
    private void ShowError(string title, Exception ex)
    {
        AppendLog(string.Format(UiText.Detail, title, ex.Message), LogLevel.Error);
        PaperDialog.Tell(DialogHost, title, ex.Message, error: true);
    }

    /// <summary>只将已知的会话、配置和系统调用失败转为界面提示。</summary>
    private static bool IsDisplayable(Exception ex) =>
        ex is Win32Exception or InvalidOperationException or InvalidDataException
           or COMException or DllNotFoundException or EntryPointNotFoundException
           or UnauthorizedAccessException or ArgumentException or IOException or System.Security.SecurityException;

    // ── 数据记录 ─────────────────────────────────────────────────────────
    private sealed record ResolutionOption(string Label, RemoteDesktopResolution? Resolution)
    {
        /// <summary>返回分辨率选择框使用的标题。</summary>
        public override string ToString() => Label;
    }

    private sealed record ScalingModeOption(string Label, PreviewScalingMode Mode)
    {
        /// <summary>返回缩放方式选择框使用的标题。</summary>
        public override string ToString() => Label;
    }
}
