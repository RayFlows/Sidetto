// 文件职责：用测试账户验证身份不明时撤销各项独立能力。
namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountAccessTests
{
    [TestMethod]
    public void UnknownOwnerCannotBorrowDesktopToolsOrIndependentPermissions()
    {
        var local = new FakeAccounts();
        var accounts = new SessionAccounts(local);
        Assert.IsFalse(accounts.Access.Verified);
        accounts.Refresh(FakeAccounts.Main, null);
        Assert.IsTrue(accounts.Access.DesktopAgent && accounts.Access.DesktopStartup(true));
        Assert.IsFalse(accounts.Access.RemoteRecovery(true, true));
        local.Accounts.Add(new("Second", "independent", "test"));
        local.ChildSid = "independent";
        accounts.Refresh(FakeAccounts.Main, FakeAccounts.Child);
        Assert.AreEqual(new SessionBinding(new(1), "independent", new(5)), accounts.Binding);
        Assert.IsTrue(accounts.Access.Independent && accounts.Access.Clipboard);
        Assert.IsFalse(accounts.Access.DesktopAgent || accounts.Access.DesktopStartup(true) ||
            accounts.Access.RemoteRecovery(true, false));
        local.ChildSid = "unknown";
        accounts.Refresh(FakeAccounts.Main, FakeAccounts.Child);
        Assert.IsFalse(accounts.Access.Verified || accounts.Access.Clipboard);
        Assert.Throws<InvalidOperationException>(() => _ = accounts.Binding);
    }
}
