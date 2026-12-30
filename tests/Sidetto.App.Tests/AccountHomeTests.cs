// 文件职责：在离屏纸面上操作账户首页。会话、账户、凭据、连接及工作区使用测试替身。
using System.Reflection;
using Microsoft.Win32;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed partial class AccountHomeTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _key = @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N");
    private readonly FakeAccounts _local = new();
    private readonly List<string?> _requests = [];
    private readonly List<DialogResult> _answers = [];
    private readonly List<string> _unexpectedErrors = [];
    private int _dialogs;

    /// <summary>移除本次隔离配置。</summary>
    [TestCleanup]
    public void CleanUp()
    {
        Registry.CurrentUser.DeleteSubKey(_key, false);
        Assert.IsEmpty(_unexpectedErrors, string.Join(Environment.NewLine, _unexpectedErrors));
    }

    /// <summary>以虚构身份创建真实客户端页面，避免创建顶层句柄、注册快捷键或准备 RDP。</summary>
    private ParchmentPreviewForm Create(Panel host, AccountVault? vault = null,
        Action<string, string>? showError = null, Action<SessionId>? signOutSession = null, Action? onConfirmation = null,
        string? logDirectory = null, Action<string>? openFolder = null,
        Func<DateTime, DateTime, CancellationToken, EarlyFailure, Task<bool>>? checkFailure = null,
        IStartupInventory? startupInventory = null, bool independentAgentInstalled = false,
        ReleaseUpdateFeed? updates = null, Action<PaperDialog>? inspectDialog = null)
    {
        _local.Accounts.Add(new("Sidetto-Admin", "admin", "test"));
        _local.Admins.Add("admin");
        vault ??= new AccountVault(sid => new(() => sid == null, () => sid == null ? Dummy() : null,
            _ => Assert.Fail(), () => Assert.Fail()));
        var workspace = new FakeSharedWorkspaceService();
        workspace.SetLocation(Path.Combine(AppContext.BaseDirectory, "account-home", "Workspace"));
        var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            logDirectory ?? Path.Combine(AppContext.BaseDirectory, "account-home"), openFolder: openFolder, pollSessions: false, sessionInspector: _local,
            settingsKey: _key, updateFeed: updates, requestPreviewConnection: item => _requests.Add(item?.UserName),
            credentialCheck: new CredentialSaveCheck(_ => Task.CompletedTask),
            readRemoteApps: () => default, localAccounts: _local, vault: vault, registerDesktopKeys: false,
            checkFailure: checkFailure, startupInventory: startupInventory, independentAgentInstalled: independentAgentInstalled,
            showAccountDialog: dialog =>
            {
                inspectDialog?.Invoke(dialog);
                foreach (var box in All(dialog).OfType<CheckBox>()) box.Checked = true;
                onConfirmation?.Invoke();
                return _answers[_dialogs++];
            }, workspace: workspace, accountHome: true,
            showError: showError ?? ((title, message) => _unexpectedErrors.Add($"{title}: {message}")),
            signOutSession: signOutSession ?? (_ => Assert.Fail("未预期的注销请求。")),
            askLoginMethod: () => throw new AssertFailedException("未预期的主桌面登录引导。"),
            enableChildSessions: () => throw new AssertFailedException("离屏测试不应启用子会话。"));
        Set(window, "_nextRdpCheck", long.MaxValue);
        Set(window, "_rdpPrepared", true);
        host.Controls.Add(All(window).OfType<PaperSurface>().Single());
        host.CreateControl();
        window.DisplayPrivilegeCheck(true);
        Refresh(window);
        return window;

        WindowsChildSessionCredentials Dummy()
        {
            using var value = new System.Security.SecureString();
            value.AppendChar('x');
            return new(_local.Desktop.Name, "test", value);
        }
    }

    /// <summary>选「只切换位置」后直接显示新位置。选择期间重复点击不打开第二个选择器。</summary>
    [STATestMethod]
    public void SwitchingWorkspaceWithoutMovingImmediatelyUpdatesTheOpenPage()
    {
        using var root = new Panel { Size = new(900, 640) };
        using var form = Create(root);
        Button(root, UiText.Workspace).PerformClick();
        _answers.Add(DialogResult.Yes);
        string next = Path.Combine(AppContext.BaseDirectory, "account-home", "Other");
        var action = form.ChangeWorkspaceLocationAsync(old =>
        {
            Assert.AreNotEqual(next, old);
            Assert.IsTrue(form.ChangeWorkspaceLocationAsync(_ => throw new AssertFailedException()).IsCompletedSuccessfully);
            return next;
        });
        Assert.IsTrue(action.IsCompletedSuccessfully);
        Assert.AreEqual(1, _dialogs);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.AccessibleDescription == next));
        Assert.IsTrue(Button(root, UiText.WorkspaceChangeLocation).Enabled);
    }

    /// <summary>系统行只提供复制，两种账户的提示独立更新。长名称和小窗口下都能看到完整版本。</summary>
    [STATestMethod]
    [DataRow(772, 544, false)]
    [DataRow(772, 544, true)]
    [DataRow(1252, 742, false)]
    public void SystemCheckCopiesDisplayedWindowsVersion(int width, int height, bool parchment)
    {
        if (parchment) Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        using var root = new Panel { Size = new(width, height) };
        using var form = Create(root);
        var copies = new List<string>();
        form.WriteWindowsClipboard = copies.Add;
        Button(root, UiText.HomeChecks).PerformClick();
        var table = All(root).OfType<PaperSurface.CheckTable>().Single();
        var value = (LinkLabel)table.GetControlFromPosition(2, 0)!;
        // 这里不访问真实服务。离屏图用就绪示例补齐图标和状态。
        var service = table.GetControlFromPosition(0, 5)!;
        var privilege = table.GetControlFromPosition(0, 3)!;
        service.Text = privilege.Text;
        service.ForeColor = privilege.ForeColor;
        table.GetControlFromPosition(2, 5)!.Text = UiText.Ready;
        var hint = (ToolTip)Field(form, "_commandHints");
        Assert.AreEqual(0, value.LinkArea.Length);
        string name = DisplayLanguage.IsEnglish ? "Windows 11 Pro for Workstations" : "Windows 11 专业工作站版";
        Assert.AreEqual("", table.GetControlFromPosition(0, 0)!.Text);
        var desktop = (SessionSupportIndicator)table.GetControlFromPosition(0, 1)!;
        var separate = (SessionSupportIndicator)table.GetControlFromPosition(0, 2)!;
        CollectionAssert.AreEqual(new[] { UiText.Os, UiText.DesktopSession, UiText.SeparateSession, UiText.AccessLevel,
            UiText.ChildSessions, UiText.RemoteDesktop, UiText.MainDesktop, UiText.Credentials },
            Enumerable.Range(0, table.RowCount).Select(i => table.GetControlFromPosition(1, i)!.Text).ToArray());
        var specs = WindowsFeedback.Create(name, new Version(10, 0, 26200), "25H2", "26200", 10251)!;
        form.DisplayWindowsEdition(new(name, EditionMark.Desktop, specs));
        Assert.AreEqual(specs.Specifications, value.Text);
        Assert.IsTrue(new[] { desktop, separate }.All(icon => !icon.TabStop && icon.Text == "✓"));
        Assert.AreEqual(UiText.SessionSupported, table.GetControlFromPosition(2, 1)!.Text);
        Assert.AreEqual(UiText.SessionSupported, table.GetControlFromPosition(2, 2)!.Text);
        Assert.AreEqual(value.Text.Length, value.LinkArea.Length);
        Assert.AreEqual(UiText.CopySpecsHint, hint.GetToolTip(value));
        Assert.IsTrue(value.TabStop && value.Visible);
        Capture(root, parchment ? "version-parchment" : "version");
        Assert.IsTrue(table.GetControlFromPosition(1, 0)!.Right <= value.Left && value.Right <= table.ClientSize.Width);
        Assert.IsTrue(value.GetPreferredSize(new Size(value.Width, 0)).Height <= value.Height);
        Assert.IsEmpty(copies);
        ((IButtonControl)value).PerformClick();
        Assert.AreEqual(specs.Specifications, copies.Single());
        var older = WindowsFeedback.Create(name, new Version(10, 0, 26200), "25H2", "26200", 9457)!;
        form.DisplayWindowsEdition(new(name, EditionMark.Desktop, older));
        Assert.IsTrue(separate.TabStop && separate.Text == "\uE7BA");
        Assert.AreEqual(UiText.SessionMayNotWork, table.GetControlFromPosition(2, 2)!.Text);
        Assert.IsTrue(!desktop.TabStop && desktop.Text == "✓");
        StringAssert.Contains(separate.AccessibleDescription, "26200.9457");
        StringAssert.Contains(separate.AccessibleDescription, "26200.9974");
        // 检查真实气泡里的说明和链接，不弹出顶层窗口或打开浏览器。
        var popup = (PaperHintBubble)Field(Field(separate, "_hint"), "_popup");
        var content = popup.Items.OfType<ToolStripControlHost>().Single().Control;
        Assert.IsTrue(All(content).Any(c => c.Text == UiText.SeparateSessionHint));
        Assert.AreEqual(UiText.ReportSeparateSession, All(content).OfType<LinkLabel>().Single().AccessibleName);
        Assert.IsFalse(popup.Visible);
        Capture(root, parchment ? "support-parchment" : "support");
        Assert.AreEqual(UiText.CopySpecsHint, hint.GetToolTip(value));
        ((IButtonControl)value).PerformClick();
        CollectionAssert.AreEqual(new[] { specs.Specifications, older.Specifications }, copies);
        form.DisplayWindowsEdition(new(name, EditionMark.Desktop));
        Assert.AreEqual(name, value.Text);
        Assert.IsFalse(value.TabStop);
        Assert.AreEqual(0, value.LinkArea.Length);
        Assert.IsTrue(string.IsNullOrEmpty(hint.GetToolTip(value)));
        form.DisplayWindowsEdition(null);
        Assert.IsTrue(desktop.TabStop && separate.TabStop);
        Assert.AreEqual(UiText.EditionUnknown, value.Text);
        Assert.AreEqual(0, value.LinkArea.Length);
        Assert.AreEqual(0, _dialogs);
    }

    /// <summary>独立账户的黄色提示既不拦截试连，也不取代账户页上本次连接的进度。</summary>
    [STATestMethod]
    public void SeparateAccountWarningStillAllowsAnAttemptAndShowsProgress()
    {
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root);
        form.DisplayWindowsEdition(new("Windows 11", EditionMark.Desktop,
            WindowsFeedback.Create("Windows 11", new Version(10, 0, 26200), "25H2", "26200", 9457)));
        var checks = Button(root, UiText.HomeChecks);
        Assert.AreEqual(UiText.HomePassed, checks.AccessibleDescription);
        Button(root, "Sidetto-Admin").PerformClick();
        Refresh(form);
        Assert.AreEqual(UiText.HomeReview, checks.AccessibleDescription);
        Assert.IsFalse((bool)Field(form, "_checksFailed"));
        All(root).OfType<SessionTile>().Single().PerformClick();
        All(root).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == UiText.AccountPassword).Text = Guid.NewGuid().ToString("N");
        Button(root, UiText.ConnectOnce).PerformClick();
        Assert.AreEqual("Sidetto-Admin", _requests.Single());
        form.UpdateHeaderStatus(RdpPreviewConnectionState.Connecting, null);
        form.SwitchMainView(RdpPreviewConnectionState.Connecting);
        typeof(ParchmentPreviewForm).GetMethod("RefreshHome", Private)!.Invoke(form, null);
        Assert.AreEqual(UiText.Connecting, ((Control)Field(form, "_accountNotice")).Text);
        Assert.AreEqual(0, _dialogs);
    }

    /// <summary>验证最小与常规布局、右侧导航、凭据生命周期、账户默认值及重连归属。</summary>
    [STATestMethod]
    [DataRow(772, 544)]
    [DataRow(1252, 742)]
    public void NavigationAndReconnectRespectAccount(int width, int height)
    {
        using var root = new Panel { Size = new(width, height) };
        using var form = Create(root);
        void Click(string text) => Button(root, text).PerformClick();
        var tile = All(root).OfType<SessionTile>().Single();
        Assert.IsTrue(tile.Visible);
        Assert.IsTrue(tile.Width > 400);
        Assert.AreEqual(UiText.ConnectChild, tile.Text);
        Capture(root, "desktop");
        Click(UiText.HomeChecks);
        Assert.IsFalse(tile.Visible);
        Assert.AreEqual(8, All(root).OfType<PaperSurface.CheckTable>().Single().RowCount);
        Capture(root, "checks");
        Click(UiText.HomeGeneral);
        var muted = All(root).OfType<SettingsSwitch>().Single(x => x.Visible && x.Text == UiText.Mute);
        bool before = muted.Checked;
        muted.Checked = !before;
        var preferences = new AccountPreviewPreferences(_key);
        Assert.AreEqual(!before, preferences.ReadDefaults().Muted);
        Assert.AreEqual(before, preferences.ForAccount(_local.Desktop.Sid).Muted);
        Capture(root, "general");
        Click(UiText.HomeAdd);
        Assert.IsTrue(All(root).OfType<AccountEditor>().Any(c => c.Visible));
        Capture(root, "create");
        // 模拟另一个窗口在用户离开通用设置后改了默认值。
        var other = preferences.EditDefaults();
        Assert.IsTrue(other.SaveMuted(before));
        Back(root);
        Assert.AreSame(muted, All(root).OfType<SettingsSwitch>().Single(x => x.Visible && x.Text == UiText.Mute));
        Assert.AreEqual(before, muted.Checked);
        bool share = !other.ShareClipboard;
        Assert.IsTrue(other.SaveClipboard(share));
        muted.Checked = !before;
        Assert.AreEqual(share, preferences.ReadDefaults().ShareClipboard);
        Assert.AreEqual(!before, preferences.ReadDefaults().Muted);
        Assert.AreEqual(before, preferences.ForAccount(_local.Desktop.Sid).Muted);
        Click(UiText.DesktopAccount);
        Click(UiText.HomeSettings);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.AccessibleName == UiText.RemoteResolution));
        Capture(root, "options");
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.ShareClipboard));
        Assert.IsFalse(All(root).Any(c => c.Visible && c.Text == UiText.DisplayHint));
        Click(UiText.HomeLogin);
        Assert.IsFalse(All(root).Any(c => c.Visible && (c.Text == UiText.ChangeRole || c.Text == UiText.DeleteOwn)));
        Capture(root, "login-desktop");
        Click(UiText.HomeAssistant);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.EnableAssistant));
        Click(UiText.ActivityLog);
        Assert.IsTrue(All(root).OfType<ActivityLogView>().Single().Visible);
        Capture(root, "log");
        Click(UiText.Workspace);
        Assert.IsTrue(All(root).OfType<WorkspaceDropBox>().Any(c => c.Visible));
        Click("Sidetto-Admin");
        Assert.AreEqual("admin", _local.SelectedSid);
        tile.PerformClick();
        var editor = All(root).OfType<InlineCredentialEditor>().Single();
        Capture(root, "credentials");
        TextBox field = All(editor).OfType<TextBox>().Single(x => x.AccessibleName == UiText.AccountPassword);
        field.Text = Guid.NewGuid().ToString("N");
        Click(UiText.DesktopAccount);
        Assert.IsTrue(editor.IsDisposed);
        Assert.AreEqual(0, field.TextLength);
        Assert.IsEmpty(_requests);
        _local.ChildSid = "admin";
        Refresh(form);
        Assert.AreEqual(UiText.Reconnect, tile.Text);
        Assert.IsTrue(Button(root, UiText.SignOutChild).Enabled);
        Capture(root, "reconnect");
        Set(form, "_homeLive", true);
        Set(form, "_desktopReady", true);
        typeof(ParchmentPreviewForm).GetMethod("RefreshHome", Private)!.Invoke(form, null);
        Assert.IsTrue(tile.Watch.Visible);
        Assert.IsTrue(Button(root, UiText.Disconnect).Right < Button(root, UiText.SignOutChild).Left);
        Capture(root, "connected");
        Set(form, "_homeLive", false);
        Set(form, "_desktopReady", false);
        Refresh(form);
        tile.PerformClick();
        Assert.IsTrue(All(root).OfType<InlineCredentialEditor>().Single().Visible);
        All(root).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == UiText.AccountPassword).Text = Guid.NewGuid().ToString("N");
        Click(UiText.ConnectOnce);
        Assert.AreEqual("Sidetto-Admin", _requests.Single());
        Assert.AreEqual(0, _local.Created + _local.Changes + _local.DeleteAttempts);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>设置快捷键不能丢失正在编辑的账户。主动离开时仍须销毁编辑页和密码。</summary>
    [STATestMethod]
    [DataRow("credentials")]
    [DataRow("create")]
    [DataRow("role")]
    public void SettingsShortcutPreservesAccountDraftUntilExplicitNavigation(string page)
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        form.OpenHomeSettingsFromHotkey();
        Assert.IsTrue(Button(root, UiText.ToggleWatch).Visible);
        if (page == "create") Button(root, UiText.HomeAdd).PerformClick();
        else
        {
            Button(root, "Sidetto-Admin").PerformClick();
            Button(root, UiText.HomeSettings).PerformClick();
            Button(root, UiText.HomeLogin).PerformClick();
            if (page == "role") Button(root, UiText.ChangeRole).PerformClick();
        }
        var editor = All(root).Single(x => x.Visible && x is InlineCredentialEditor or AccountEditor);
        var password = All(editor).OfType<TextBox>().SingleOrDefault(x => x.Visible && x.AccessibleName == UiText.AccountPassword);
        if (page != "role")
        {
            Assert.IsNotNull(password);
            password.Text = Guid.NewGuid().ToString("N");
        }
        form.OpenHomeSettingsFromHotkey();
        Assert.IsTrue(editor.Visible && !editor.IsDisposed);
        if (password != null) Assert.AreEqual(32, password.TextLength);
        Button(root, UiText.HomeGeneral).PerformClick();
        Assert.IsTrue(editor.IsDisposed);
        if (password != null) Assert.AreEqual(0, password.TextLength);
        Assert.IsEmpty(_requests);
        Assert.AreEqual(0, _local.Created + _local.Changes + _local.DeleteAttempts);
    }

    /// <summary>从添加页返回时重建工作区；通用设置始终是同一页，旧的快捷键录入必须结束。</summary>
    [STATestMethod]
    public void BackFromAddReopensWorkspaceAndGeneralSettings()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        void Click(string title) => Button(root, title).PerformClick();
        var workspace = Button(root, UiText.Workspace);
        workspace.PerformClick();
        var path = Path.Combine(AppContext.BaseDirectory, "account-home", "Workspace");
        Assert.AreEqual(path, workspace.AccessibleDescription);
        var dropBox = All(root).OfType<WorkspaceDropBox>().Single(x => x.Visible);
        Click(UiText.HomeAdd);
        Assert.IsTrue(dropBox.IsDisposed);
        Assert.AreEqual(path, workspace.AccessibleDescription);
        Back(root);
        Assert.IsTrue(All(root).OfType<WorkspaceDropBox>().Single().Visible);
        Click(UiText.HomeGeneral);
        var shortcut = Button(root, UiText.ToggleWatch);
        var style = All(root).OfType<SettingsStyleOption>().Single(x => x.Visible && x.Checked);
        Assert.IsTrue(All(root).Any(x => x.Visible && x.Text == UiText.CheckRepair));
        var original = shortcut.AccessibleDescription;
        shortcut.PerformClick();
        Assert.AreNotEqual(original, shortcut.AccessibleDescription);
        Click(UiText.HomeAdd);
        Assert.IsFalse(style.Visible);
        Back(root);
        Assert.IsTrue(style.Visible);
        Assert.AreSame(shortcut, Button(root, UiText.ToggleWatch));
        Assert.AreEqual(original, shortcut.AccessibleDescription);
    }

    /// <summary>返回类型页时重读当前账户；编辑期间若身份改变，直接回到新账户桌面并清掉创建草稿。</summary>
    [STATestMethod]
    public void BackFromAddRestoresRoleOnlyForTheOriginalAccount()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        void Click(string title) => Button(root, title).PerformClick();
        TextBox Password() => All(root).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == UiText.AccountPassword);
        Click("Sidetto-Admin");
        Click(UiText.HomeSettings);
        Click(UiText.HomeLogin);
        Click(UiText.ChangeRole);
        var role = All(root).OfType<AccountEditor>().Single();
        Click(UiText.HomeAdd);
        Assert.IsTrue(role.IsDisposed);
        var draft = Password();
        draft.Text = Guid.NewGuid().ToString("N");
        Click(UiText.HomeAdd);
        Assert.AreSame(draft, Password());
        Back(root);
        Assert.IsTrue(draft.IsDisposed);
        Assert.AreEqual(0, draft.TextLength);
        var name = All(root).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == UiText.LocalAccountName);
        Assert.IsTrue(name.ReadOnly);
        Assert.AreEqual("Sidetto-Admin", name.Text);
        Back(root);
        Click(UiText.ChangeRole);
        Click(UiText.HomeAdd);
        draft = Password();
        draft.Text = Guid.NewGuid().ToString("N");
        _local.SelectedSid = null;
        Back(root);
        Assert.IsTrue(draft.IsDisposed);
        Assert.AreEqual(0, draft.TextLength);
        Assert.IsTrue(All(root).OfType<SessionTile>().Single().Visible);
        Assert.IsFalse(All(root).OfType<AccountEditor>().Any());
        Assert.AreEqual(0, _local.Created + _local.Changes + _local.DeleteAttempts);
        Assert.IsEmpty(_requests);
    }

    /// <summary>取消删除后仍可编辑；已有子会话时，两项账户操作都不能执行，分辨率只能在注销后修改。</summary>
    [STATestMethod]
    public void LoginPageGuardsAccountOperationsAndRetainedResolution()
    {
        using var root = new Panel { Size = new(1100, 740) };
        using var form = Create(root);
        void Click(string title) => Button(root, title).PerformClick();
        Click("Sidetto-Admin");
        Click(UiText.HomeSettings);
        Click(UiText.HomeLogin);
        _answers.Add(DialogResult.Cancel);
        Click(UiText.DeleteOwn);
        Assert.AreEqual(1, _dialogs);
        Assert.IsTrue(Button(root, UiText.ChangeRole).Enabled);
        _local.ChildSid = "admin";
        Refresh(form);
        Click(UiText.HomeSettings);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.HomeSizeLock));
        Assert.IsFalse(All(root).Single(c => c.Visible && c.AccessibleName == UiText.RemoteResolution).Enabled);
        Assert.IsFalse(Button(root, UiText.HomeRestore).Enabled);
        Click(UiText.HomeLogin);
        Assert.IsFalse(Button(root, UiText.DeleteOwn).Enabled);
        Assert.IsFalse(Button(root, UiText.ChangeRole).Enabled);
        Click(UiText.DeleteOwn);
        Assert.AreEqual(1, _dialogs);
        Assert.AreEqual(0, _local.DeleteAttempts + _local.Changes);
    }

    /// <summary>图标换成其他字形不能改变是否允许连接；系统明确未启用时应打开环境检查。</summary>
    [STATestMethod]
    public void ConnectionUsesCapabilityInsteadOfIndicatorText()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        var tile = All(root).OfType<SessionTile>().Single();
        var icon = (Label)Field(form, "_checkCapabilityIcon");
        typeof(ParchmentPreviewForm).GetMethod("UpdateCapabilityCheck", Private)!.Invoke(form, [false]);
        icon.Text = "✓";
        tile.PerformClick();
        Assert.IsEmpty(_requests);
        Assert.IsTrue(All(root).OfType<PaperSurface.CheckTable>().Single().Visible);
        Refresh(form);
        Button(root, UiText.DesktopAccount).PerformClick();
        icon.Text = "OK";
        tile.PerformClick();
        Assert.AreEqual(_local.Desktop.Name, _requests.Single());
    }

    /// <summary>旧的普通启动和免提醒偏好不允许继续连接或观看，也不再出现在设置页。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(null)]
    public void OldSettingsCannotAuthorizeConnection(bool? administrator)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key);
        key.SetValue("RequestAdministratorOnStartup", 0);
        key.SetValue("HideConnectionPrivilegeReminder", 1);
        using var root = new Panel { Size = new(926, 646) };
        var errors = new List<string>();
        using var form = Create(root, showError: (title, _) => errors.Add(title));
        form.DisplayPrivilegeCheck(administrator);
        var tile = All(root).OfType<SessionTile>().Single();
        tile.PerformClick();
        tile.Watch.PerformClick();
        Assert.IsEmpty(_requests);
        Assert.AreEqual(0, _dialogs);
        CollectionAssert.AreEqual(new[] { UiText.HomeRights, UiText.HomeRights }, errors);
        Button(root, UiText.HomeGeneral).PerformClick();
        Assert.IsFalse(All(root).OfType<SettingsSwitch>().Any(s => s.Visible && s.Text.Contains("管理员")));
    }

    /// <summary>两个窗口各自持有控件；在任一窗口更改都同步到当前账户和另一份选项。</summary>
    [STATestMethod]
    public void DisplayAndInputOptionsStayInTheirWindowAndShareOneAccountBinding()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        Button(root, UiText.HomeSettings).PerformClick();
        var live = (Control)Field(form, "_liveStack");
        var home = (Control)Field(form, "_displayStack");
        var store = new AccountPreviewPreferences(_key);
        Assert.IsFalse(live.Contains(Button(root, UiText.HomeRestore)));
        foreach (string title in new[] { UiText.ShareClipboard, UiText.Mute, UiText.GameMouse, UiText.KeepAspect })
        {
            var a = All(home).OfType<SettingsSwitch>().Single(s => s.Text == title);
            var b = All(live).OfType<SettingsSwitch>().Single(s => s.Text == title);
            Assert.AreNotSame(a, b);
            bool old = a.Checked;
            a.Checked = !old;
            Assert.AreEqual(!old, b.Checked, title);
            if (title == UiText.ShareClipboard) Assert.AreEqual(!old, store.ForAccount(_local.Desktop.Sid).ShareClipboard);
            b.Checked = old;
            Assert.AreEqual(old, a.Checked, title);
            Assert.IsTrue(home.Contains(a) && live.Contains(b));
        }
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>只在明确指定位置时保存测试数据的离屏图，不读取桌面。</summary>
    private static void Capture(Panel root, string page)
    {
        if (Environment.GetEnvironmentVariable("SIDETTO_HOME_CAPTURE") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using Bitmap bitmap = new(root.Width, root.Height);
        root.DrawToBitmap(bitmap, root.ClientRectangle);
        bitmap.Save(Path.Combine(dir, $"{page}-{root.Width}.png"));
    }

    /// <summary>模拟一次状态轮询。</summary>
    private static void Refresh(Form form) => typeof(ParchmentPreviewForm).GetMethod("RefreshSessionStatus", Private)!.Invoke(form, null);
    /// <summary>只改变测试窗口的准备标志，不实际加载原生连接。</summary>
    private static void Set(Form form, string name, object value) => typeof(ParchmentPreviewForm).GetField(name, Private)!.SetValue(form, value);
    /// <summary>使用可见按钮执行真实点击路径。</summary>
    private static Button Button(Control root, string text) => All(root).OfType<Button>().Single(c => c.Visible && c.Text == text);
    /// <summary>点击当前页标题旁的返回按钮。</summary>
    private static void Back(Control root) =>
        All(root).OfType<Button>().Single(x => x.Visible && x.AccessibleName == UiText.HomeBack).PerformClick();
    /// <summary>遍历已挂载的离屏控件树。</summary>
    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(All(child)));
    /// <summary>读取页面和气泡的内部控件，不用打开实际窗口。</summary>
    private static object Field(object owner, string name) =>
        owner.GetType().GetField(name, Private)!.GetValue(owner)!;
}
