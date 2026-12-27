/*
 * 文件职责：离屏核对旧窗口的真实设置控件是否跟随账户切换，并在保留子会话时显示原账户的选择。
 * 使用模拟账户、模拟工作区与隔离注册表，不准备 ActiveX、不注册快捷键、不请求真实连接。
 */
using System.Reflection;
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountPreferencesBindingTests
{
    private readonly string _key = @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N");
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>只清除当前测试创建的随机配置键。</summary>
    [TestCleanup]
    public void CleanUp() => Registry.CurrentUser.DeleteSubKey(_key, false);

    /// <summary>点账户选项后实际控件和保存目标一起变化，重连始终采用原子会话账户。</summary>
    [STATestMethod]
    public void AccountSwitchBindsDisplayAudioAndRetainedSessionOwner()
    {
        var local = new FakeAccounts();
        local.Accounts.Add(new("Admin", "admin", "test"));
        local.Accounts.Add(new("Standard", "standard", "test"));
        local.Admins.Add("admin");
        var store = new AccountPreviewPreferences(_key);
        store.Initialize(local.Desktop.Sid, local.Accounts.Select(a => a.Sid));
        Assert.IsTrue(store.ForAccount("admin").SaveDisplay(new(new(1500, 900)), true));
        Assert.IsTrue(store.ForAccount("admin").SaveMuted(false));
        Assert.IsTrue(store.ForAccount("standard").SaveDisplay(new(new(1280, 800)), false));
        var vault = new AccountVault(_ => new(() => false, () => throw new AssertFailedException(),
            _ => Assert.Fail(), () => Assert.Fail()));
        using var form = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "account-preferences-check"), pollSessions: false,
            sessionInspector: local, settingsKey: _key, requestPreviewConnection: _ => Assert.Fail(),
            readRemoteApps: () => default, localAccounts: local, vault: vault,
            registerDesktopKeys: false, showAccountDialog: _ => throw new AssertFailedException(),
            workspace: new FakeSharedWorkspaceService());
        using var home = new Panel { Size = new(776, 545) };
        var paper = All(form).OfType<PaperSurface>().Single();
        home.Controls.Add(paper.Parent!.Parent!);
        home.CreateControl();
        var accountsPage = All(home).OfType<Button>().Single(button => button.Text == UiText.LoginAccounts);
        if (accountsPage.Visible) accountsPage.PerformClick();
        var mute = Field<CheckBox>(form, "_muteAudioToggle");
        var panel = Field<ChildSessionPreviewPanel>(form, "_previewPanel");
        void Select(string sid) => All(home).OfType<AccountChoice>()
            .Single(choice => choice.Tag is LoginAccount account && account.Sid == sid).PerformClick();
        void Refresh() => typeof(ParchmentPreviewForm).GetMethod("RefreshSessionStatus", Private)!.Invoke(form, null);

        Select("admin");
        Assert.AreEqual("admin", local.SelectedSid);
        Assert.AreEqual(new RemoteDesktopResolution(1500, 900), panel.Settings.Resolution);
        Assert.IsFalse(mute.Checked);
        mute.Checked = true;
        Assert.IsTrue(store.ForAccount("admin").Muted);
        Select("standard");
        Assert.AreEqual(new RemoteDesktopResolution(1280, 800), panel.Settings.Resolution);
        Assert.IsTrue(mute.Checked);
        mute.Checked = false;
        Assert.IsFalse(store.ForAccount("standard").Muted);
        Select("admin");
        Assert.IsTrue(mute.Checked);
        Assert.AreEqual(new RemoteDesktopResolution(1500, 900), panel.Settings.Resolution);

        // 模拟另一个窗口选了标准账户，但管理员子会话仍保留。轮询必须回到实际拥有者。
        Select("standard");
        local.ChildSid = "admin";
        Refresh();
        Assert.AreEqual(new RemoteDesktopResolution(1500, 900), panel.Settings.Resolution);
        Assert.IsTrue(mute.Checked);
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        object? saved = key.GetValue(AccountPreviewPreferences.ValueName);
        Refresh();
        Refresh();
        Assert.AreEqual(saved, key.GetValue(AccountPreviewPreferences.ValueName));
        Assert.IsFalse(new PreviewPreferences(_key).GameMouse);
        Assert.IsFalse(form.IsHandleCreated);
        Assert.AreEqual(0, local.Created + local.Changes + local.DeleteAttempts);
    }

    /// <summary>读取控件引用，不创建主窗句柄。</summary>
    private static T Field<T>(ParchmentPreviewForm form, string name) =>
        (T)typeof(ParchmentPreviewForm).GetField(name, Private)!.GetValue(form)!;

    /// <summary>枚举离屏控件树。</summary>
    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(All(child)));
}
