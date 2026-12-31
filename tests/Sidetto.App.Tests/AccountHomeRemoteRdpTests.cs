// 文件职责：在真实的离屏首页点击远程桌面入口，用替身验证选项、错误显示与本机预览隔离。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>中英文、两种装扮与小窗口下均能打开独立页面。无效参数不创建连接，离页清除密码。</summary>
    [STATestMethod]
    [DataRow(1100, 682, false)]
    [DataRow(1100, 682, true)]
    [DataRow(772, 482, false)]
    public void RemoteRdpPageValidatesFieldsAndClearsDraft(int width, int height, bool parchment)
    {
        if (parchment) Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        _local.Accounts.Add(new("Sidetto-Test", "standard", "test"));
        using var root = new Panel { Size = new(width, height) };
        using var form = Create(root);
        int windows = 0;
        form.RemoteRdpWindowFactory = () => { windows++; return new FakeRemoteRdpWindow(); };
        Assert.IsEmpty(All(root).OfType<RemoteRdpPage>());
        var entry = Button(root, UiText.RemoteRdpName);
        var general = Button(root, UiText.HomeGeneral);
        Assert.IsTrue(general.Bottom <= general.Parent!.Height);
        entry.PerformClick();
        var page = All(root).OfType<RemoteRdpPage>().Single();
        Assert.IsTrue(page.Visible);
        TextBox Input(string name) => All(page).OfType<TextBox>().Single(c => c.AccessibleName == name);
        var password = Input(UiText.Password);
        Assert.AreNotEqual('\0', password.PasswordChar);
        Assert.AreEqual("3389", Input(UiText.RemoteRdpPort).Text);
        Assert.IsTrue(All(page).OfType<TextBox>().All(c => c.Visible && c.Width > 64));
        Assert.IsTrue(All(page).OfType<SettingsSwitch>().All(c => c.Visible && !c.Checked));
        Assert.IsFalse(All(page).OfType<RemoteRdpPreviewControl>().Any());
        Capture(root, parchment ? "remote-rdp-parchment" : "remote-rdp");
        Button(page, UiText.Connect).PerformClick();
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text == UiText.RemoteRdpInvalidServer));
        Input(UiText.RemoteRdpServer).Text = "pc.example.test";
        Input(UiText.RemoteRdpPort).Text = "123abc";
        Button(page, UiText.Connect).PerformClick();
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text == UiText.RemoteRdpInvalidPort));
        Input(UiText.RemoteRdpPort).Text = "3389";
        Input(UiText.RemoteRdpUser).Text = "fixture";
        Button(page, UiText.Connect).PerformClick();
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text == UiText.EnterPassword));
        password.Text = Guid.NewGuid().ToString("N");
        form.OpenHomeSettingsFromHotkey();
        Assert.IsTrue(page.Visible && page.HasDraftPassword);
        general.PerformClick();
        Assert.IsFalse(page.Visible || password.CanUndo || page.HasDraftPassword);
        Assert.AreEqual(0, windows);
        Assert.IsEmpty(_requests);
    }

    /// <summary>远端错误应在切页后仍可找到。修改目标时移除原目标的状态和遗留密码。</summary>
    [STATestMethod]
    public void RemoteRdpErrorsFollowTheLastSubmittedTarget()
    {
        using var root = new Panel { Size = new(772, 482) };
        using var form = Create(root);
        var window = new FakeRemoteRdpWindow();
        form.RemoteRdpWindowFactory = () => window;
        var entry = Button(root, UiText.RemoteRdpName);
        entry.PerformClick();
        var page = All(root).OfType<RemoteRdpPage>().Single();
        TextBox Input(string name) => All(page).OfType<TextBox>().Single(c => c.AccessibleName == name);
        var server = Input(UiText.RemoteRdpServer);
        var password = Input(UiText.Password);
        server.Text = "pc.example.test";
        Input(UiText.RemoteRdpUser).Text = "fixture";
        password.Text = Guid.NewGuid().ToString("N");
        Button(page, UiText.Connect).PerformClick();
        Button(root, UiText.DesktopAccount).PerformClick();
        window.Report(RdpPreviewEvent.Disconnected, 516);
        entry.PerformClick();
        Assert.IsTrue(page.Connection.Status.Error);
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text.Contains(UiText.RemoteRdpNetwork, StringComparison.Ordinal)));
        password.Text = Guid.NewGuid().ToString("N");
        server.Text = "second.example.test";
        Assert.IsFalse(page.HasDraftPassword || password.CanUndo || page.Connection.Status.Error);
        Assert.AreEqual("", page.Connection.Status.Message);
        Assert.IsTrue(Button(page, UiText.Connect).Enabled);
        Assert.IsEmpty(_requests);
    }

    /// <summary>让本机与远程同时处于连接流程，验证切页、输入选项、重连和断开都不串到本机请求。</summary>
    [STATestMethod]
    public void RemoteRdpActionsDoNotChangeTheLocalConnectionOrLogCredentials()
    {
        using var root = new Panel { Size = new(1100, 682) };
        using var form = Create(root);
        var local = (ConnectionCoordinator)Field(form, "_coordinator");
        var preview = ((ChildSessionPreviewPanel)Field(form, "_previewPanel")).PreviewControl;
        All(root).OfType<SessionTile>().Single().PerformClick();
        local.NoticeSink(new(RdpPreviewEvent.Connected));
        var original = local.State.Current;
        Assert.IsNotNull(original);
        int requests = _requests.Count;
        var originalOptions = (preview.ShareClipboard, preview.RelativeMouseForConnection);
        var first = new FakeRemoteRdpWindow { ClipboardEnabled = false };
        var second = new FakeRemoteRdpWindow();
        var windows = new Queue<FakeRemoteRdpWindow>([first, second]);
        form.RemoteRdpWindowFactory = windows.Dequeue;
        var entry = Button(root, UiText.RemoteRdpName);
        entry.PerformClick();
        var page = All(root).OfType<RemoteRdpPage>().Single();
        TextBox Input(string name) => All(page).OfType<TextBox>().Single(c => c.AccessibleName == name);
        SettingsSwitch Option(string text) => All(page).OfType<SettingsSwitch>().Single(c => c.Text == text);
        Input(UiText.RemoteRdpServer).Text = "pc.example.test";
        Input(UiText.RemoteRdpPort).Text = "3391";
        Input(UiText.RemoteRdpUser).Text = "RemoteFixture";
        Input(UiText.Domain).Text = "RemoteDomain";
        string secret = Guid.NewGuid().ToString("N") + "密";
        var password = Input(UiText.Password);
        password.Text = secret;
        Option(UiText.RemoteRdpClipboard).Checked = true;
        Button(page, UiText.Connect).PerformClick();
        Assert.AreEqual(secret.Length, first.Submitted!.Length);
        Assert.IsFalse(page.HasDraftPassword || password.CanUndo);
        Assert.AreEqual("RemoteFixture", first.Profile!.UserName);
        Assert.AreEqual("RemoteDomain", first.Profile.Domain);
        Assert.AreEqual(3391, first.Profile.Port);
        Assert.IsTrue(first.Profile.ShareClipboard && !first.Profile.RelativeMouseMode);
        Assert.IsFalse(Input(UiText.RemoteRdpServer).Enabled);
        first.Report(RdpPreviewEvent.Connected);
        first.Report(RdpPreviewEvent.LoginComplete);
        StringAssert.Contains(first.Status.Message, UiText.RemoteRdpClipboardBlocked);
        Button(root, UiText.DesktopAccount).PerformClick();
        Assert.IsFalse(page.Visible || first.Disposed);
        entry.PerformClick();
        Button(page, UiText.RemoteRdpOpen).PerformClick();
        Assert.AreEqual(1, first.Shown);
        Option(UiText.RemoteRdpClipboard).Checked = false;
        Option(UiText.RemoteRdpMouse).Checked = true;
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text == UiText.RemoteRdpApply));
        Button(page, UiText.Reconnect).PerformClick();
        Assert.IsNull(second.Profile);
        first.Report(RdpPreviewEvent.Disconnected, 1);
        Assert.IsTrue(second.Profile!.RelativeMouseMode && !second.Profile.ShareClipboard);
        second.Report(RdpPreviewEvent.LoginComplete);
        Button(page, UiText.Disconnect).PerformClick();
        second.Report(RdpPreviewEvent.Disconnected, 1);
        Assert.IsTrue(second.Disposed && Input(UiText.RemoteRdpServer).Enabled);
        Button(page, UiText.Reconnect).PerformClick();
        Assert.IsTrue(All(page).Any(c => c.Visible && c.Text == UiText.EnterPassword));
        Assert.AreEqual(original, local.State.Current);
        Assert.AreEqual(requests, _requests.Count);
        Assert.AreEqual(originalOptions, (preview.ShareClipboard, preview.RelativeMouseForConnection));
        Assert.IsFalse(preview.IsHandleCreated || form.IsHandleCreated);
        var log = ((ActivityLogView)Field(form, "_eventLog")).Text;
        foreach (string marker in new[] { "RemoteFixture", "RemoteDomain", secret, "pc.example.test" })
            Assert.IsFalse(log.Contains(marker, StringComparison.Ordinal));
    }
}
