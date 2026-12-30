/*
 * 文件名称：ParchmentPreviewForm.cs
 * 文件职责：
 *   装配预览面板与桌面功能模块，协调窗口事件、状态轮询和界面刷新。
 *   账户首页保留在主窗；连接时由独立铜框窗口承载原生 RDP 面板。
 *   功能完整性：与 ClassicPreviewForm 保持功能对等，不裁减任何会话操作。
 *
 * 安全边界：
 *   - 保存前交给 Windows 验证，保存项由当前用户的 Windows 凭据管理器保管，连接时交给本机 RDP 控件。
 *   - 关闭预览与退出首页分别处理。注销前重新核对请求、身份及父子关系。
 *   - 不在标题、日志或控件 Text 中暴露密码。
 */

using System.ComponentModel;
using System.Diagnostics;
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
internal sealed partial class ParchmentPreviewForm : BronzeFramedForm, IPreviewWindowCommands
{
    private static readonly Color CardLight   = Color.FromArgb(244, 238, 224);
    private static readonly Color TextOnLight = Color.FromArgb(72,  48,  48);  // 浅底文字
    private static readonly Color TextMuted   = Color.FromArgb(103, 82, 65);  // 纸面上的次要文字
    private static readonly Color StatusWarn  = Color.FromArgb(192, 144, 72);  // 警告/等待
    private static readonly Color StatusErr   = Color.FromArgb(150, 80,  72);  // 错误

    // ── 服务 ─────────────────────────────────────────────────────────────
    private readonly ISessionInspector _sessionInspector;
    private readonly Func<Task> _enableChildSessions;
    private readonly ConnectionLogin _login;
    private readonly Func<(CredentialChoice Choice, bool Remember)> _askLoginMethod;
    private readonly AccountVault _vault;
    private readonly Func<PaperDialog, DialogResult> _showAccountDialog;
    private readonly Action<string, string> _showError;
    private readonly bool _registerDesktopKeys;
    private readonly CredentialSaveCheck _credentialCheck;
    private readonly string _settingsKey;
    private readonly ActivityLog _activityLog;
    private readonly PreviewPreferences _previewPreferences;
    private readonly AccountPreviewPreferences _accountPreferences;
    private IPreviewPreferences _connectionPreferences;
    private readonly ChildSessionPreviewPanel _previewPanel;
    private readonly PreviewHostWindow? _previewHost;
    private readonly System.Windows.Forms.Timer _refreshTimer = new();

    // ── UI 控件引用 ───────────────────────────────────────────────────────
    private Panel?  _centerCard;
    private ReconnectSurface? _reconnectSurface;
    private LinkLabel? _systemText;
    private SessionSupportIndicator _desktopSupport = null!, _separateSupport = null!;
    private Label?  _checkCapabilityIcon;
    private Label?  _checkCapabilityText;
    private Label?  _checkParentIcon;
    private Label?  _checkParentText;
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
    private SettingsComboBox? _scalingModeSelector;
    private CheckBox?        _muteAudioToggle;
    private SettingsSwitch?  _relativeMouseToggle;
    private ActivityLogView? _eventLog;
    private bool _canDisconnect;
    private bool _canLogoff;

    // ── 状态 ─────────────────────────────────────────────────────────────
    private bool _refreshInProgress;
    private PreviewSharing _sharing = null!;
    private PreviewProgress? CurrentProgress => _remoteControl.Progress;
    private bool _awaitingReconnect { get => _coordinator.Recovering; set => _coordinator.Recovering = value; }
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
        IStartupInventory? startupInventory = null, Func<(CredentialChoice Choice, bool Remember)>? askLoginMethod = null,
        IRemoteControlProvider? remoteProvider = null, CredentialSaveCheck? credentialCheck = null,
        Func<RemoteAppInstallations>? readRemoteApps = null, ILocalAccounts? localAccounts = null,
        AccountVault? vault = null, bool registerDesktopKeys = true,
        Func<PaperDialog, DialogResult>? showAccountDialog = null,
        ISharedWorkspaceService? workspace = null, bool accountHome = false,
        Action<string, string>? showError = null, Action<SessionId>? signOutSession = null,
        Func<DateTime, DateTime, CancellationToken, EarlyFailure, Task<bool>>? checkFailure = null,
        bool? independentAgentInstalled = null)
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
        _independentAgentInstalled = accountHome && (independentAgentInstalled ?? (_watchSessionChanges && IndependentSessionAgent.Installed()));
        if (_watchSessionChanges && typeof(Program).Assembly == System.Reflection.Assembly.GetEntryAssembly())
        {
            _assistant = new AssistantLink(AppendLog, new WindowsChildSessionProcessLauncher());
            _assistant.Unavailable += message => ShowShortcutResult(message, ShortcutIcon.Warning);
        }
        ReadAssistantSettings();
        _recovery = new(WindowsParentSessionRecovery.RecoverAsync, AppendLog);
        _remoteControl = new(remoteProvider ?? new UuRemoteProvider(), this);
        _readRemoteApps = readRemoteApps ?? RemoteAppInstallations.Read;
        ReadRemoteSettings();
        _sessionInspector = sessionInspector ?? new WindowsSessionInspector();
        _enableChildSessions = enableChildSessions ?? ChildSessionEnableCommand.EnableAsync;
        _coordinator = new(_accounts, _sessionInspector, new RdpConnectionTransport(_previewPanel.PreviewControl, requestPreviewConnection),
            signOutSession ?? new WindowsChildSessionTerminator().LogoffCurrentChildSession,
            checkFailure ?? (_watchSessionChanges ? ChildConnectionFailure.CheckAsync : null), OpenChildBroker,
            checkUnlock: _watchSessionChanges && _accountHome ? UnlockFailure.CheckAsync : null);
        _connection = _coordinator.State;
        _connection.Changed += state =>
        {
            if (state.Active || !_access.Independent || !_assistantChild.HasValue) return;
            _ = _assistant?.StopAsync();
            _assistantChild = null;
        };
        _childShortcut = new(() => _recording == null && HasPreviewFocus() ? CurrentInputTarget() : null);
        _vault = vault ?? AccountVault.Windows(credentialStore);
        _showAccountDialog = showAccountDialog ?? (dialog => dialog.ShowDialog(DialogHost));
        _showError = showError ?? ((title, message) => PaperDialog.Tell(DialogHost, title, message, error: true));
        _credentialCheck = credentialCheck ?? new();
        _login = new(_accounts, _vault, new CredentialConnectionGuide(settingsKey));
        _askLoginMethod = askLoginMethod ?? (() => CredentialReminderDialog.Ask(this));
        _activityLog = new(logDirectory, openFolder, AppendLogLine);
        _resolutionCheck = new(VerifiedDisplay, AppendLog, text => ShowShortcutResult(text, ShortcutIcon.Warning));
        _coordinator.Log += AppendLog;
        if (_accountHome)
        {
            _coordinator.Failure += PresentFailure;
            _coordinator.UnlockDenied += QueueUnlockHelp;
        }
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
            _previewHost = new PreviewHostWindow(this, Size, MinimumSize);
            _sessionWindow = new(ShowSessionWindow, HideSessionWindow);
            WindowSizeMemory.Attach(_previewHost, settingsKey, "SessionWindowSize");
            FixHomeSize(work);
        }
        BuildLayout();
        _coordinator.Notice += OnRdpNotice;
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
            if (_access.DesktopStartup(_administrator == true)) _ = InitializeStartupInventoryAsync();
        };
        if (pollSessions) ConfigureRefreshTimer();
        string privilege = _administrator switch { true => UiText.Administrator, false => UiText.StandardUser, null => UiText.AdminUnknown };
        AppendLog(string.Format(UiText.AppStarted, Program.DisplayName, _updates.Current.Text, Environment.OSVersion.Version, privilege));
        RefreshSessionNow();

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
            _coordinator.Dispose();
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
        if (_registerDesktopKeys) Application.AddMessageFilter(this);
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
        PaperSurface container = new(compositeChildren: true) { Margin = Padding.Empty, AutoScroll = true };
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
        _systemText = new LinkLabel
        {
            Text = UiText.Loading, LinkArea = new LinkArea(0, 0), TabStop = false, UseMnemonic = false,
            LinkColor = TextOnLight, ActiveLinkColor = PaperFieldSurface.Brass, LinkBehavior = LinkBehavior.HoverUnderline,
            Anchor = AnchorStyles.Right
        };
        _systemText.LinkClicked += CopyWindowsVersion;
        AddCheckRow(_checkRows, 0, UiText.Os, value: _systemText);
        _desktopSupport = new(_labelFont, _drawerArrowFont, UiText.DesktopSessionHint);
        _separateSupport = new(_labelFont, _drawerArrowFont, UiText.SeparateSessionHint, UiText.ReportSeparateSession, () => OpenIssue(46));
        AddCheckRow(_checkRows, 1, UiText.DesktopSession, statusIcon: _desktopSupport);
        AddCheckRow(_checkRows, 2, UiText.SeparateSession, statusIcon: _separateSupport);
        (_privilegeIcon, _privilegeText) = AddCheckRow(_checkRows, 3, UiText.AccessLevel);
        (_checkCapabilityIcon, _checkCapabilityText) = AddCheckRow(_checkRows, 4, UiText.ChildSessions, _enableChildButton);
        (_checkRdpIcon, _checkRdpText) = AddCheckRow(_checkRows, 5, UiText.RemoteDesktop);
        (_checkParentIcon, _checkParentText) = AddCheckRow(_checkRows, 6, UiText.MainDesktop);
        (_checkCredentialIcon, _checkCredentialText) = AddCheckRow(_checkRows, 7, UiText.Credentials, _configureCredentialsButton);

        _checkRows.ResumeLayout(false);
    }

    /// <summary>构造由状态色标、字段名和右对齐动态值组成的一行。</summary>
    private (Label Icon, Label Value) AddCheckRow(TableLayoutPanel table, int row, string caption, Button? action = null,
        SessionSupportIndicator? statusIcon = null, Label? value = null)
    {
        Label icon = (Label?)statusIcon ?? new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty, Font = _labelFont };
        icon.AutoSize = true;
        Label label = new() { AutoSize = true, Text = caption, Font = _sectionFont, ForeColor = TextMuted,
            Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft };
        value ??= new Label { Dock = DockStyle.Fill };
        value.AccessibleName = caption + UiText.StatusSuffix;
        value.AutoSize = true;
        value.TextAlign = ContentAlignment.MiddleRight;
        value.Font = _bodyFont;
        value.ForeColor = TextOnLight;
        icon.BackColor = label.BackColor = value.BackColor = Color.Transparent;
        statusIcon?.BindRow(label, value);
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

    /// <summary>用户点气泡里的链接后才打开对应的 GitHub 议题，不附带本机信息。</summary>
    private void OpenIssue(int number) => OpenProjectPage($"issues/{number}", number);

    /// <summary>仅接受代码中的项目相对路径。问题和日志留在本机。</summary>
    private void OpenProjectPage(string path, int? issue = null)
    {
        try
        {
            string url = $"https://github.com/RayFlows/Sidetto/{path}";
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            if (issue.HasValue) AppendLog(string.Format(UiText.OpenIssueError, issue.Value, ex.Message), LogLevel.Warning);
            else
            {
                AppendLog(FailureDetail.Format(UiText.FaqOpenError, ex), LogLevel.Error);
                _showError(UiText.Faq, UiText.FaqOpenError);
            }
        }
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
                if (AssistantEnabled && _desktopReady) _assistant?.RequestOpen();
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
    public void ReleaseFieldFocus()
    {
        Form host = DialogHost;
        for (Control? current = host.ActiveControl; current != null; current = current.Parent)
        {
            if (current is not SettingsInputRow) continue;
            host.ActiveControl = null;
            return;
        }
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
    private void OnRdpNotice(RdpPreviewNotice notice, bool failed)
    {
        if (IsDisposed || Disposing) return;
        if (notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError)
        {
            _checkUuAfterLogin = false;
            _childShortcut.Stop();
            _gameMouse.Stop();
            SyncWatchMode(false);
        }
        // 协调器已经把终止事件连同本次登录上下文写成一条错误。
        if (failed) return;
        var (message, level) = RdpActivityLog.Describe(notice);
        AppendLog(_connection.Current is { } request ? $"#{request.Id} · {message}" : message, level);
    }

    /// <summary>在日志面板就绪后将窗口事件交给本次运行的活动日志。</summary>
    public void AppendLog(string message, LogLevel level = LogLevel.Info)
    {
        if (_eventLog != null && !Disposing && !IsDisposed) _activityLog.Append(message, level);
    }

    /// <summary>消息循环结束后排空日志，不让窗口和 RDP 事件等待磁盘。</summary>
    internal Task CompleteLogging() => _activityLog.CompleteAsync();

    /// <summary>将操作失败记录为错误，并在发起操作的窗口显示原因。</summary>
    private void ShowError(string title, Exception ex)
    {
        AppendLog(string.Format(UiText.Detail, title, ex.Message), LogLevel.Error);
        _showError(title, ex.Message);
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
