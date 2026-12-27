// 文件职责：使用内存凭据，覆盖主桌面和独立账户保存、回读与本次连接的边界。
using System.Security;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountCredentialFlowTests
{
    /// <summary>测试值仅用于比较，不提交给系统验证。</summary>
    internal static WindowsChildSessionCredentials Sample(string name, char token = 'x', string domain = "test")
    {
        using var value = new SecureString();
        value.AppendChar(token);
        return new(name, domain, value);
    }

    /// <summary>首次核验之前或原会话归属失效后，不能把默认选中的主桌面当作可用的凭据目标。</summary>
    [TestMethod]
    public void NoEntryUntilAccountAndSessionHaveBeenVerified()
    {
        var local = new FakeAccounts();
        var state = new SessionAccounts(local);
        var vault = new AccountVault(_ => throw new AssertFailedException("身份未核实时不应访问凭据。"));
        Assert.Throws<InvalidOperationException>(() => vault.ReadForConnection(state));
        state.Refresh(FakeAccounts.Main, null);
        Assert.IsTrue(state.Access.Verified);
        local.ChildSid = "unknown";
        state.Refresh(FakeAccounts.Main, local.TryGetChildSession());
        Assert.Throws<InvalidOperationException>(() => vault.Delete(state));
        using var sample = Sample(local.Desktop.Name);
        Assert.Throws<InvalidOperationException>(() => vault.Save(state, sample));
    }

    /// <summary>回读失败后不尝试用旧密码登录；重存成功后恢复，另一个账户始终不受影响。</summary>
    [TestMethod]
    [DataRow(false, "missing")]
    [DataRow(false, "stale")]
    [DataRow(false, "domain")]
    [DataRow(false, "owner")]
    [DataRow(false, "unavailable")]
    [DataRow(true, "missing")]
    [DataRow(true, "stale")]
    [DataRow(true, "domain")]
    [DataRow(true, "owner")]
    [DataRow(true, "unavailable")]
    public void ReadbackFailureBlocksOnlyAffectedAccount(bool separate, string failure)
    {
        var local = new FakeAccounts { SelectedSid = separate ? "second" : null };
        local.Accounts.Add(new("Independent", "second", "test"));
        var state = new SessionAccounts(local);
        state.Refresh(FakeAccounts.Main, null);
        var target = state.Selected;
        var other = separate ? local.Desktop : local.Accounts.Single();
        string? targetKey = separate ? target.Sid : null;
        string? otherKey = separate ? null : other.Sid;
        int writes = 0, checks = 0;
        var vault = new AccountVault(sid => new(() => true, () =>
        {
            if (sid == otherKey) return Sample(other.Name);
            Assert.AreEqual(targetKey, sid);
            checks++;
            return writes == 1 ? failure switch
            {
                "missing" => null,
                "stale" => Sample(target.Name, 'y'),
                "domain" => Sample(target.Name, domain: "other"),
                "owner" => Sample(other.Name),
                _ => throw new IOException()
            } : Sample(target.Name);
        }, _ => { Assert.AreEqual(targetKey, sid); writes++; }, () => Assert.Fail()));
        using var first = Sample(target.Name);
        if (failure == "owner")
            Assert.Throws<InvalidOperationException>(() => vault.Save(state, first));
        else if (failure == "unavailable")
            Assert.Throws<IOException>(() => vault.Save(state, first));
        else
            Assert.Throws<InvalidDataException>(() => vault.Save(state, first));
        Assert.Throws<InvalidDataException>(() => vault.ReadForConnection(state));
        Assert.AreEqual((1, 1), (writes, checks));
        state.Select(other);
        using var unaffected = vault.ReadForConnection(state);
        Assert.AreEqual(other.Name, unaffected!.UserName);
        state.Select(target);
        vault.Save(state, first);
        using var confirmed = vault.ReadForConnection(state);
        Assert.AreEqual(target.Name, confirmed!.UserName);
        Assert.AreEqual((2, 3), (writes, checks));
    }

    /// <summary>主桌面用原有入口回读空域、本机或指定域。即使旧保存项可用，也不能把它当作刚保存的新密码。</summary>
    [TestMethod]
    [DataRow("")]
    [DataRow(".")]
    [DataRow("test")]
    public void DesktopSaveChecksSameEntryAndPreservesDomain(string domain)
    {
        var state = new SessionAccounts(new FakeAccounts());
        state.Refresh(FakeAccounts.Main, null);
        int reads = 0, writes = 0;
        var vault = new AccountVault(sid =>
        {
            Assert.IsNull(sid);
            return new(() => true, () =>
            {
                reads++;
                return Sample(state.Desktop.Name, writes == 0 ? 'y' : 'x', domain);
            }, input => { Assert.AreEqual(domain, input.Domain); writes++; }, () => Assert.Fail());
        });
        using var previous = vault.ReadForConnection(state);
        Assert.AreEqual(domain, previous!.Domain);
        using var credential = Sample(state.Desktop.Name, domain: domain);
        vault.Save(state, credential);
        Assert.AreEqual((1, 2), (writes, reads));
    }
}
