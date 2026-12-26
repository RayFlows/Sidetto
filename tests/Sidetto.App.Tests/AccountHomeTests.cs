// 文件职责：在离屏纸面上操作账户首页。会话、账户、凭据、连接及工作区使用测试替身。
using System.Reflection;
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountHomeTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _key = @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N");
    private readonly FakeAccounts _local = new();
    private readonly List<string?> _requests = [];
    private readonly List<DialogResult> _answers = [];
    private int _dialogs;

    /// <summary>移除本次隔离配置。</summary>
    [TestCleanup]
    public void CleanUp() => Registry.CurrentUser.DeleteSubKey(_key, false);

    /// <summary>以虚构身份创建真实客户端页面，避免创建顶层句柄、注册快捷键或准备 RDP。</summary>
    private ParchmentPreviewForm Create(Panel host)
    {
        _local.Accounts.Add(new("Sidetto-Admin", "admin", "test"));
        _local.Admins.Add("admin");
        var vault = new AccountVault(sid => new(() => sid == null, () => sid == null ? Dummy() : null,
            _ => Assert.Fail(), () => Assert.Fail()));
        var workspace = new FakeSharedWorkspaceService();
        workspace.SetLocation(Path.Combine(AppContext.BaseDirectory, "account-home", "Workspace"));
        var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "account-home"), pollSessions: false, sessionInspector: _local,
            settingsKey: _key, requestPreviewConnection: item => _requests.Add(item?.UserName),
            readRemoteApps: () => default, localAccounts: _local, vault: vault, registerDesktopKeys: false,
            showAccountDialog: dialog =>
            {
                foreach (var box in All(dialog).OfType<CheckBox>()) box.Checked = true;
                return _answers[_dialogs++];
            }, workspace: workspace, accountHome: true);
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

    /// <summary>用户取消后不发请求，只有继续且勾选时后续连接才不再提醒。</summary>
    [STATestMethod]
    public void AccessReminderPrecedesConnectionAndRemembersOnlyAcceptance()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        form.DisplayPrivilegeCheck(false);
        _answers.AddRange([DialogResult.Cancel, DialogResult.OK]);
        var tile = All(root).OfType<SessionTile>().Single();
        tile.PerformClick();
        Assert.IsEmpty(_requests);
        tile.PerformClick();
        tile.PerformClick();
        Assert.AreEqual(2, _dialogs);
        Assert.AreEqual(2, _requests.Count);
        Assert.IsTrue(_requests.All(x => x == _local.Desktop.Name));
    }

    /// <summary>连接前后的设置页共用同一套控件，切换页面不会丢失当前账户绑定。</summary>
    [STATestMethod]
    public void DisplayAndInputOptionsMoveBetweenHomeAndLiveSettings()
    {
        using var root = new Panel { Size = new(926, 646) };
        using var form = Create(root);
        Button(root, UiText.HomeSettings).PerformClick();
        var display = All(root).Single(c => c.Visible && c.AccessibleName == UiText.RemoteResolution);
        var input = All(root).Single(c => c.Visible && c.Text == UiText.ShareClipboard);
        var liveStack = (Control)Field(form, "_liveStack");
        var restore = Button(root, UiText.HomeRestore);

        typeof(ParchmentPreviewForm).GetMethod("HostConnectionOptions", Private)!
            .Invoke(form, [true]);
        Assert.IsTrue(liveStack.Contains(display) && liveStack.Contains(input));
        Assert.IsFalse(liveStack.Contains(restore));

        typeof(ParchmentPreviewForm).GetMethod("HostConnectionOptions", Private)!
            .Invoke(form, [false]);
        Assert.IsTrue(root.Contains(display) && root.Contains(input));
        Assert.IsTrue(display.Visible && input.Visible && restore.Visible);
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
    /// <summary>读取页面内部的单例控件，验证连接前后没有重复创建设置实例。</summary>
    private static object Field(Form form, string name) =>
        typeof(ParchmentPreviewForm).GetField(name, Private)!.GetValue(form)!;
}
