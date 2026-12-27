// 文件职责：通过新版首页真实选项切换身份，捕获提交的剪贴板和鼠标协商值，不启动 RDP。
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.Tests.AccountCredentialFlowTests;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AccountInputsAreIndependentAndOnlyAppliedToTheirConnection(bool installed)
    {
        _local.Accounts.Add(new("Sidetto-Test", "standard", "test"));
        var vault = new AccountVault(sid => new(() => true, () => Sample(sid switch
        {
            "admin" => "Sidetto-Admin", "standard" => "Sidetto-Test", _ => _local.Desktop.Name
        }), _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(980, 712) };
        using var form = Create(root, vault, independentAgentInstalled: installed);
        var preview = ((ChildSessionPreviewPanel)Field(form, "_previewPanel")).PreviewControl;
        var tile = All(root).OfType<SessionTile>().Single();
        void Select(string name)
        {
            Button(root, name).PerformClick();
            Button(root, UiText.HomeSettings).PerformClick();
        }
        SettingsSwitch Option(string label) => All(root).OfType<SettingsSwitch>().Single(x => x.Visible && x.Text == label);
        void Connect(bool clipboard, bool relative)
        {
            Button(root, UiText.HomeDesktop).PerformClick();
            tile.PerformClick();
            Assert.AreEqual(clipboard, preview.ShareClipboard);
            Assert.AreEqual(relative, preview.RelativeMouseForConnection);
        }
        Select("Sidetto-Admin");
        foreach (string label in new[] { UiText.GameMouse, UiText.ShareClipboard })
        {
            Assert.IsTrue(Option(label).Enabled, label);
            Assert.IsFalse(Option(label).Checked, label);
            Option(label).Checked = true;
        }
        Button(root, UiText.HomeStartup).PerformClick();
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == (installed ? UiText.IndependentStartupSaved : UiText.IndependentStartupInstall)));
        Connect(true, !installed);
        Select("Sidetto-Test");
        Assert.IsFalse(Option(UiText.GameMouse).Checked || Option(UiText.ShareClipboard).Checked);
        Connect(false, false);
        Select(UiText.DesktopAccount);
        Assert.IsTrue(Option(UiText.ShareClipboard).Checked);
        Option(UiText.GameMouse).Checked = true;
        Connect(true, false);
        Select("Sidetto-Admin");
        Assert.IsTrue(Option(UiText.GameMouse).Checked && Option(UiText.ShareClipboard).Checked);
        Assert.HasCount(3, _requests);
        Assert.IsFalse(form.IsHandleCreated || preview.IsHandleCreated);
    }

    /// <summary>用离屏开关和快捷键入口验证账户偏好及观看保护，不创建输入代理。</summary>
    [STATestMethod]
    [DataRow("admin", true)]
    [DataRow("standard", true)]
    [DataRow("standard", false)]
    public void IndependentHotkeyAndBothSettingsHonorWatchAndInstallation(string sid, bool installed)
    {
        _local.Accounts.Add(new("Child", "standard", "test"));
        _local.SelectedSid = sid;
        using var root = new Panel { Size = new(924, 656) };
        using var form = Create(root, independentAgentInstalled: installed);
        Button(root, UiText.HomeSettings).PerformClick();
        SettingsSwitch Mouse(string stack) => All((Control)Field(form, stack)).OfType<SettingsSwitch>()
            .Single(s => s.Text == UiText.GameMouse);
        var home = Mouse("_displayStack");
        var live = Mouse("_liveStack");
        Set(form, "_desktopReady", true);
        void Watch(bool active) => typeof(ParchmentPreviewForm).GetMethod("UpdateWatchDisplay", Private)!
            .Invoke(form, [active, active]);
        void Toggle() => typeof(ParchmentPreviewForm).GetMethod("ToggleMouseFromHotkey", Private)!.Invoke(form, null);
        Watch(false);
        Assert.AreEqual(installed, home.Enabled);
        Assert.AreEqual(installed, live.Enabled);
        Toggle();
        Assert.AreEqual(installed, live.Checked);
        Assert.AreEqual(installed, home.Checked);
        Watch(true);
        Assert.IsFalse(home.Enabled || live.Enabled);
        Toggle();
        Assert.AreEqual(installed, new AccountPreviewPreferences(_key).ForAccount(sid).GameMouse);
        Watch(false);
        Assert.AreEqual(installed, live.Checked);
        Toggle();
        Assert.IsFalse(live.Checked || home.Checked);
        Assert.IsEmpty(_requests);
        Assert.IsFalse(form.IsHandleCreated);
    }
}
