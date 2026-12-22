// 文件职责：用内存账户、存储和快照测试独立登录。禁止调用 Windows 账户、登录或远控写入接口。
using System.Security;
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

internal sealed class FakeAccounts : ILocalAccounts, ISessionInspector
{
    public LoginAccount Desktop { get; } = new("Lin", "desktop-id", "test");
    public LoginAccount? Registered { get; set; }
    public string? SelectedSid { get; set; }
    internal bool Admin, Invalid, RefuseGrant;
    internal string? ChildSid;
    internal int Created, Changes;
    internal static SessionSnapshot Main => new(new(1), SessionConnectionState.Active, false, DateTimeOffset.UtcNow) { IsLocked = false };
    internal static SessionSnapshot Child => new(new(5), SessionConnectionState.Disconnected, true, DateTimeOffset.UtcNow) { IsLocked = true };
    public SessionSnapshot GetCurrentSession() => Main;
    public SessionSnapshot? TryGetChildSession() => ChildSid == null ? null : Child;
    public bool IsChildSessionsEnabled() => true;
    public bool Exists(string name) => name.Equals("Taken", StringComparison.OrdinalIgnoreCase) || Registered?.Name == name;
    public bool IsAdministrator(LoginAccount account) => Invalid ? throw new InvalidOperationException() : Admin;
    public void Create(string name, WindowsChildSessionCredentials credential)
    {
        Registered = new(name, "independent-id", "test");
        Created++;
    }
    public void SetAdministrator(LoginAccount account, bool enabled)
    {
        Assert.AreEqual(Registered, account);
        Changes++;
        if (RefuseGrant) throw new InvalidOperationException();
        Admin = enabled;
    }
    public bool Matches(LoginAccount account, SessionId session) => session.Value == 1 ? account == Desktop : account.Sid == ChildSid;
    public bool Matches(LoginAccount account, WindowsChildSessionCredentials credential) => account.Name == credential.UserName;
}

[TestClass]
public sealed class SessionAccountsTests
{
    private readonly FakeAccounts _local = new();

    /// <summary>模拟重启客户端，从持久层读取选择而不是沿用上个对象。</summary>
    private SessionAccounts Open()
    {
        var state = new SessionAccounts(_local);
        state.Refresh(FakeAccounts.Main, _local.TryGetChildSession());
        return state;
    }

    /// <summary>仅构造随机测试字段，不向系统验证。</summary>
    private static WindowsChildSessionCredentials Dummy(string name)
    {
        using var value = new SecureString();
        value.AppendChar('x');
        return new(name, "test", value);
    }

    [TestMethod]
    public void UpgradeAndRestartKeepIndependentEntriesSeparate()
    {
        var names = new Dictionary<string, string> { ["legacy"] = "Lin" };
        var vault = new AccountVault(sid =>
        {
            string key = sid ?? "legacy";
            return new(() => names.ContainsKey(key), () => names.TryGetValue(key, out var name) ? Dummy(name) : null,
                c => names[key] = c.UserName, () => names.Remove(key));
        });
        var state = Open();
        Assert.AreEqual(_local.Desktop, state.Selected);
        using var old = state.Check(vault.For(state).Read());
        Assert.AreEqual("Lin", old!.UserName);
        using var secret = Dummy("Own");
        var own = state.Create("Own", false, secret);
        Assert.AreEqual(0, _local.Changes);
        Assert.IsFalse(vault.For(state).HasSavedCredentials());
        Assert.Throws<InvalidOperationException>(() => state.Check(Dummy("Lin")));
        vault.For(state).Save(secret);
        state = Open();
        using var other = state.Check(vault.For(state).Read());
        Assert.AreEqual("Own", other!.UserName);
        state.Select(state.Desktop);
        vault.For(Open()).Delete();
        state.Select(own);
        Assert.IsTrue(vault.For(Open()).HasSavedCredentials());
        _local.Registered = own with { Sid = "new-id" };
        _local.SelectedSid = "new-id";
        Assert.IsFalse(vault.For(Open()).HasSavedCredentials());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(".")]
    [DataRow("Lin")]
    [DataRow("a@b")]
    [DataRow("TAKEN")]
    [DataRow("This account name is too long")]
    public void InvalidAndExistingNamesNeverReachCreation(string name)
    {
        var state = Open();
        using var secret = Dummy("Own");
        Assert.Throws<InvalidOperationException>(() => state.Create(name, true, secret));
        Assert.AreEqual(0, _local.Created + _local.Changes);
    }

    [TestMethod]
    public void FailedGrantRetainsAccountAndCannotRepeatCreation()
    {
        using var secret = Dummy("Own");
        _local.RefuseGrant = true;
        Assert.Throws<InvalidOperationException>(() => Open().Create("Own", true, secret));
        var state = Open();
        Assert.AreEqual(state.Desktop, state.Selected);
        Assert.IsFalse(state.Administrator);
        Assert.Throws<InvalidOperationException>(() => state.Create("Next", false, secret));
        Assert.AreEqual(1, _local.Created);
        _local.RefuseGrant = false;
        state.Select(state.Own!);
        state.ChangeRole(state.Selected, true);
        Assert.IsTrue(Open().Administrator);
        state.ChangeRole(state.Selected, false);
        Assert.IsFalse(Open().Administrator);
        Assert.AreEqual("Own", Open().Selected.Name);
    }

    [TestMethod]
    public void DisconnectedOwnerWinsAndReplacedSessionCannotBeSignedOut()
    {
        using var secret = Dummy("Own");
        var state = Open();
        var own = state.Create("Own", false, secret);
        state.Select(state.Desktop);
        _local.ChildSid = own.Sid;
        state = Open();
        state.Require(own, new SessionId(5));
        Assert.Throws<InvalidOperationException>(() => state.Select(state.Desktop));
        Assert.Throws<InvalidOperationException>(() => state.ChangeRole(own, true));
        state.Refresh(FakeAccounts.Main, FakeAccounts.Child with { Id = new(9) });
        Assert.Throws<InvalidOperationException>(() => state.Require(own, new SessionId(5)));
        _local.ChildSid = state.Desktop.Sid;
        Assert.Throws<InvalidOperationException>(() => Open().Require(own, new SessionId(5)));
        _local.ChildSid = "unknown";
        Assert.AreEqual(UiText.OwnerMismatch, Open().Problem);
        _local.ChildSid = own.Sid;
        _local.Invalid = true;
        Assert.AreEqual(UiText.OwnerMismatch, Open().Problem);
    }

    [TestMethod]
    public void LoginRightsDoNotReportBadPassword()
    {
        string rights = RdpActivityLog.Describe(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000015B))).Message;
        StringAssert.Contains(rights, UiText.LogonRightDenied);
        Assert.IsFalse(rights.Contains(UiText.CheckCredentials));
        StringAssert.Contains(RdpActivityLog.Describe(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000006A))).Message, UiText.CheckCredentials);
        Assert.IsFalse((FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active }).IsDesktopReady);
    }
}
