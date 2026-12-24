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
        All(root).OfType<Button>().Single(x => x.Visible && x.AccessibleName == UiText.HomeBack).PerformClick();
        Assert.IsTrue(muted.IsDisposed || muted.Visible);
        Click(UiText.DesktopAccount);
        Click(UiText.HomeSettings);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.AccessibleName == UiText.RemoteResolution));
        Capture(root, "options");
        Click(UiText.HomeInput);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.ShareClipboard));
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
        var displayOptions = (Control)Field(form, "_displayOptions");
        var inputOptions = (Control)Field(form, "_inputOptions");
        var liveStack = (Control)Field(form, "_liveStack");
        var displayStack = (Control)Field(form, "_displayStack");
        var inputStack = (Control)Field(form, "_inputStack");

        Assert.AreSame(displayStack, displayOptions.Parent);
        Assert.AreSame(inputStack, inputOptions.Parent);

        typeof(ParchmentPreviewForm).GetMethod("HostConnectionOptions", Private)!
            .Invoke(form, [true]);
        Assert.AreSame(liveStack, displayOptions.Parent);
        Assert.AreSame(liveStack, inputOptions.Parent);

        typeof(ParchmentPreviewForm).GetMethod("HostConnectionOptions", Private)!
            .Invoke(form, [false]);
        Assert.AreSame(displayStack, displayOptions.Parent);
        Assert.AreSame(inputStack, inputOptions.Parent);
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
    /// <summary>遍历已挂载的离屏控件树。</summary>
    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(All(child)));
    /// <summary>读取页面内部的单例控件，验证连接前后没有重复创建设置实例。</summary>
    private static object Field(Form form, string name) =>
        typeof(ParchmentPreviewForm).GetField(name, Private)!.GetValue(form)!;
}
