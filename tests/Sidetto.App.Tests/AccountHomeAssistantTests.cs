// 文件职责：在离屏新版首页切换多个账户，验证独立助手开关、全机安装提示和远控边界。
namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>恢复连接设置时，两种账户都保留助手开关、远控授权及启动项页单独保存的选择。</summary>
    [STATestMethod]
    public void RestoreConnectionDefaultsKeepsAssistantAndStartupChoices()
    {
        AssistantPreferences.WriteEnabled(_key, false);
        AssistantPreferences.WriteAllowRestore(_key, false);
        var store = new AccountPreviewPreferences(_key);
        store.Initialize(_local.Desktop.Sid, ["admin"]);
        var admin = store.ForAccount("admin");
        Assert.IsTrue(admin.SaveAssistant(false));
        Assert.IsTrue(admin.SaveStartupLoad(true));
        using var root = new Panel { Size = new(940, 648) };
        using var form = Create(root, independentAgentInstalled: true);
        foreach (var (name, sid) in new[] { (UiText.DesktopAccount, _local.Desktop.Sid), ("Sidetto-Admin", "admin") })
        {
            Button(root, name).PerformClick();
            Button(root, UiText.HomeSettings).PerformClick();
            Assert.IsFalse(form.AssistantEnabled);
            var muted = All(root).OfType<SettingsSwitch>().Single(c => c.Visible && c.Text == UiText.Mute);
            bool defaultMute = store.ReadDefaults().Muted;
            muted.Checked = !defaultMute;
            Assert.AreNotEqual(defaultMute, store.ForAccount(sid).Muted);
            _answers.Add(DialogResult.OK);
            Button(root, UiText.HomeRestore).PerformClick();
            Assert.AreEqual(defaultMute, store.ForAccount(sid).Muted);
            Assert.IsFalse(form.AssistantEnabled || form.AssistantAllowed);
            Assert.AreEqual(new AssistantPreferences(false, false), AssistantPreferences.Read(_key));
        }
        var reopened = store.ForAccount("admin").Profile;
        Assert.IsFalse(reopened.AutomaticAssistant);
        Assert.IsTrue(reopened.LoadStartupOnOpen);
        Assert.IsEmpty(_requests);
    }

    /// <summary>独立账户各自默认开启。更改后切回主桌面或另一账户，不会共享开关或出现远控授权。</summary>
    [STATestMethod]
    public void IndependentAssistantSwitchIsScopedToTheSelectedAccount()
    {
        _local.Accounts.Add(new("Sidetto-Child", "standard", "test"));
        using var root = new Panel { Size = new(940, 648) };
        using var form = Create(root, independentAgentInstalled: true);
        SettingsSwitch Open(string who, bool enabled, bool main = false)
        {
            Button(root, who).PerformClick();
            Button(root, UiText.HomeSettings).PerformClick();
            Button(root, UiText.HomeAssistant).PerformClick();
            var visible = All(root).Where(c => c.Visible).ToArray();
            Assert.AreEqual(main, visible.Any(c => c.Text == UiText.AllowSwitch));
            Assert.AreEqual(main, visible.Any(c => c.Text == UiText.RemoteConnections));
            Assert.AreEqual(main && enabled, form.AssistantAllowed);
            Assert.AreEqual(enabled, form.AssistantEnabled);
            var setting = visible.OfType<SettingsSwitch>().Single(c => c.Text == UiText.EnableAssistant);
            Assert.IsTrue(setting.Enabled);
            Assert.AreEqual(enabled, setting.Checked);
            return setting;
        }
        Open("Sidetto-Admin", true).Checked = false;
        Assert.IsFalse(form.AssistantEnabled);
        Open("Sidetto-Child", true);
        Open(UiText.DesktopAccount, true, main: true).Checked = false;
        Open("Sidetto-Admin", false).Checked = true;
        Assert.IsTrue(form.AssistantEnabled);
        Assert.IsFalse(form.AssistantAllowed);
        Assert.IsFalse(AssistantPreferences.Read(_key).Enabled);
        Open("Sidetto-Child", true).Checked = false;
        Open("Sidetto-Admin", true);
        Assert.IsFalse(new AccountPreviewPreferences(_key).ForAccount("standard").Profile.AutomaticAssistant);
        Assert.IsFalse(form.IsHandleCreated);
        Assert.IsEmpty(_requests);
    }

    /// <summary>未安装副本显示手动入口，不把主桌面的开关或远控能力暴露给独立账户。</summary>
    [STATestMethod]
    public void PortableIndependentAssistantExplainsTheManualEntry()
    {
        _local.SelectedSid = "admin";
        using var root = new Panel { Size = new(850, 640) };
        using var form = Create(root);
        Button(root, UiText.HomeSettings).PerformClick();
        Button(root, UiText.HomeAssistant).PerformClick();
        Assert.IsFalse(form.AssistantEnabled || form.AssistantAllowed);
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.HomeAssistantUnavailable));
        Assert.IsFalse(All(root).Any(c => c.Visible && (c.Text == UiText.AllowSwitch || c.Text == UiText.EnableAssistant)));
        Assert.IsEmpty(_requests);
    }
}
