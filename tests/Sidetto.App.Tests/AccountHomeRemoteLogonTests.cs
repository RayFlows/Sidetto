// 文件职责：离屏操作创建、登录设置与解锁提示。仅记录模拟授权，不访问 Windows 用户组或安全日志。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.Tests.AccountCredentialFlowTests;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>创建确认同时覆盖额外权限。加组失败时仍要保存该标准账户的凭据，不创建第二次。</summary>
    [STATestMethod]
    [DataRow("cancel")]
    [DataRow("grant")]
    [DataRow("refuse")]
    public void CreatingStandardUserRequiresExplicitRemoteChoice(string result)
    {
        _local.RefuseRemote = result == "refuse";
        int saved = 0;
        string? warning = null;
        var vault = new AccountVault(sid => new(() => saved > 0,
            () => Sample(_local.Accounts.Last().Name, 'x', Environment.MachineName),
            value => { Assert.AreEqual(_local.Accounts.Last().Sid, sid); saved++; }, () => Assert.Fail()));
        using var host = new Panel { Size = new(940, 690) };
        using var form = Create(host, vault, showError: (_, message) => warning = message);
        _answers.Add(result == "cancel" ? DialogResult.Cancel : DialogResult.OK);
        Button(host, UiText.HomeAdd).PerformClick();
        var editor = All(host).OfType<AccountEditor>().Single();
        All(editor).OfType<AccountChoice>().Single(c => c.Enabled).PerformClick();
        var remote = All(editor).OfType<SettingsSwitch>().Single(c => c.Text == UiText.RemoteLogon);
        Assert.IsTrue(remote.Visible && !remote.Checked);
        remote.Checked = true;
        All(editor).OfType<TextBox>().Single(t => t.AccessibleName == UiText.AccountPassword).Text = "x";
        Button(editor, UiText.ConfirmOwn).PerformClick();
        Assert.AreEqual(1, _dialogs);
        if (result == "cancel")
        {
            Assert.AreEqual(0, saved + _local.Created + _local.RemoteChanges.Count);
            return;
        }
        Assert.AreEqual((1, 1), (saved, _local.Created));
        Assert.AreEqual((_local.Accounts.Last().Sid, (SessionId?)null, true), _local.RemoteChanges.Single());
        Assert.AreEqual(result == "refuse", warning?.Contains(UiText.RemoteLogonCreated) == true);
        Assert.AreEqual(result == "grant", _local.RemoteState == RemoteLogonState.Managed);
        Assert.IsEmpty(_requests);
    }

    /// <summary>使用控件的点击事件，不移动系统指针。</summary>
    private static void ClickRemote(SettingsSwitch toggle) =>
        typeof(CheckBox).GetMethod("OnClick", Private)!.Invoke(toggle, [EventArgs.Empty]);

    /// <summary>有旧会话时可以管理权限，取消不写；确认后只修改原标准账户，保持同一会话。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LoginPageManagesOnlyOwnGrant(bool retained)
    {
        _local.Accounts.Add(new("Child", "standard", "test"));
        _local.SelectedSid = "standard";
        if (retained) _local.ChildSid = "standard";
        using var host = new Panel { Size = new(920, 650) };
        using var form = Create(host);
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeLogin).PerformClick();
        var toggle = All(host).OfType<SettingsSwitch>().Single(c => c.Visible && c.Text == UiText.RemoteLogon);
        Assert.IsTrue(toggle.Enabled && !toggle.Checked);
        _answers.AddRange([DialogResult.Cancel, DialogResult.OK, DialogResult.OK]);
        ClickRemote(toggle);
        Assert.IsFalse(toggle.Checked);
        Assert.IsEmpty(_local.RemoteChanges);
        ClickRemote(toggle);
        Assert.IsTrue(toggle.Checked);
        ClickRemote(toggle);
        Assert.IsFalse(toggle.Checked);
        SessionId? expected = retained ? FakeAccounts.Child.Id : null;
        Assert.AreEqual(("standard", expected, true), _local.RemoteChanges[0]);
        Assert.AreEqual(("standard", expected, false), _local.RemoteChanges[1]);
        Assert.AreEqual(expected, _local.TryGetChildSession()?.Id);
        Assert.IsEmpty(_requests);
    }

    /// <summary>管理员、主桌面、外部授权和组状态未知均不允许在设置里随意改组。</summary>
    [STATestMethod]
    [DataRow("desktop")]
    [DataRow("admin")]
    [DataRow("external")]
    [DataRow("unknown")]
    [DataRow("changed")]
    public void LoginPageNeverAdoptsOtherGrants(string scenario)
    {
        _local.Accounts.Add(new("Child", "standard", "test"));
        _local.SelectedSid = scenario switch { "desktop" => null, "admin" => "admin", _ => "standard" };
        _local.UnreadableRemote = scenario == "unknown";
        if (scenario == "external") _local.RemoteState = RemoteLogonState.External;
        using var host = new Panel { Size = new(920, 650) };
        var errors = new List<string>();
        using var form = Create(host, showError: (_, message) => errors.Add(message), onConfirmation: () => _local.ChildSid = "admin");
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeLogin).PerformClick();
        var toggle = All(host).OfType<SettingsSwitch>().SingleOrDefault(c => c.Visible && c.Text == UiText.RemoteLogon);
        if (scenario == "external") Assert.IsTrue(toggle is { Checked: true, Enabled: false });
        else if (scenario == "changed")
        {
            _answers.Add(DialogResult.OK);
            ClickRemote(toggle!);
            Assert.AreEqual(UiText.OwnerMismatch, errors.Single());
        }
        else Assert.IsNull(toggle);
        if (scenario == "unknown") Assert.IsTrue(All(host).Any(c => c.Visible && c.Text == UiText.RemoteLogonUnavailable));
        Assert.IsEmpty(_local.RemoteChanges);
    }

    /// <summary>从协调器提交模拟重连。只在拒绝仍属于同一次锁屏时提供授权，已在组内则告知检查策略。</summary>
    [STATestMethod]
    [DataRow("allow")]
    [DataRow("cancel")]
    [DataRow("unlocked")]
    [DataRow("external")]
    public void UnlockHelpRequiresFreshEvidenceAndUserApproval(string result)
    {
        _local.Accounts.Add(new("Child", "standard", "test"));
        _local.ChildSid = _local.SelectedSid = "standard";
        if (result == "external") _local.RemoteState = RemoteLogonState.External;
        using var host = new Panel { Size = new(920, 650) };
        var errors = new List<string>();
        using var form = Create(host, showError: (_, message) => errors.Add(message), onConfirmation: () =>
        {
            if (result == "unlocked") _local.Snapshot = _local.Snapshot with { IsLocked = false };
        });
        var coordinator = (ConnectionCoordinator)Field(form, "_coordinator");
        long id = coordinator.Begin(false);
        coordinator.Submit(id, null, false);
        _local.Snapshot = FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active };
        coordinator.State.Receive(id, new(RdpPreviewEvent.Connected));
        coordinator.State.Receive(id, new(RdpPreviewEvent.LogonNotice, 1385));
        coordinator.Observe(id, _local.Snapshot, false, false);
        Assert.IsTrue(coordinator.IsUnlockDenied(id));
        _answers.AddRange([result == "cancel" ? DialogResult.Cancel : DialogResult.OK, DialogResult.OK]);
        form.ShowUnlockHelp(id + 1);
        Assert.AreEqual(0, _dialogs);
        form.ShowUnlockHelp(id);
        Assert.AreEqual(result == "allow" ? 2 : result == "external" ? 0 : 1, _dialogs);
        if (result == "external") Assert.AreEqual(string.Format(UiText.RemoteLogonPolicy, "Child"), errors.Single());
        else Assert.IsEmpty(errors);
        Assert.AreEqual(result == "allow" ? 1 : 0, _local.RemoteChanges.Count);
        Assert.HasCount(1, _requests);
        Assert.IsTrue(coordinator.State.Current!.Active);
    }
}
