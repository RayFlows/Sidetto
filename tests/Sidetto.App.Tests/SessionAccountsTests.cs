// 文件职责：用内存账户、存储和快照测试独立登录。禁止调用 Windows 账户、登录或远控写入接口。
using System.Security;
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

internal sealed class FakeAccounts : ILocalAccounts, ISessionInspector, IRemoteLogon
{
    public LoginAccount Desktop { get; } = new("Lin", "desktop-id", "test");
    public List<LoginAccount> Accounts { get; } = [];
    public IReadOnlyList<LoginAccount> Registered => Accounts;
    internal readonly HashSet<string> Admins = [];
    public string? SelectedSid { get; set; }
    internal bool RefuseGrant;
    internal string? InvalidSid;
    internal string? ChildSid;
    internal int Created, Changes, DeleteAttempts;
    internal bool RefuseDelete, KeepRegistration;
    internal static SessionSnapshot Main => new(new(1), SessionConnectionState.Active, false, DateTimeOffset.UtcNow) { IsLocked = false };
    internal static SessionSnapshot Child => new(new(5), SessionConnectionState.Disconnected, true, DateTimeOffset.UtcNow) { IsLocked = true };
    public SessionSnapshot GetCurrentSession() => Main;
    internal SessionSnapshot Snapshot = Child;
    public SessionSnapshot? TryGetChildSession() => ChildSid == null ? null : Snapshot;
    internal RemoteLogonState RemoteState;
    internal bool RefuseRemote, UnreadableRemote;
    internal List<(string Sid, SessionId? Child, bool Enabled)> RemoteChanges { get; } = [];

    /// <summary>模拟成员状态和无法读组的情况，不查询当前电脑。</summary>
    public RemoteLogonState ReadRemoteLogon(LoginAccount account) =>
        UnreadableRemote ? throw new InvalidOperationException() : RemoteState;

    /// <summary>只记录来自测试界面的授权操作。</summary>
    public RemoteLogonState SetRemoteLogon(LoginAccount account, SessionId? expectedChild, bool enabled)
    {
        RemoteChanges.Add((account.Sid, expectedChild, enabled));
        if (RefuseRemote) throw new InvalidOperationException(UiText.LocalChanged);
        return RemoteState = enabled ? RemoteLogonState.Managed : RemoteLogonState.Off;
    }
    public bool IsChildSessionsEnabled() => true;
    public bool Exists(string name) => name.Equals("Taken", StringComparison.OrdinalIgnoreCase) || Accounts.Any(a => a.Name == name);
    public bool IsAdministrator(LoginAccount account) => account.Sid == InvalidSid ? throw new InvalidOperationException() : Admins.Contains(account.Sid);
    public LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credential)
    {
        var account = new LoginAccount(name, $"independent-{++Created}", "test");
        Accounts.Add(account);
        if (admin) SetAdministrator(account, true);
        return account;
    }
    public void SetAdministrator(LoginAccount account, bool enabled)
    {
        Assert.Contains(account, Accounts);
        Changes++;
        if (RefuseGrant) throw new InvalidOperationException();
        if (enabled) Admins.Add(account.Sid);
        else Admins.Remove(account.Sid);
    }
    /// <summary>模拟 Windows 明确拒绝和系统删除成功但登记写回失败两种结果。</summary>
    public bool Delete(LoginAccount account, bool administrator)
    {
        DeleteAttempts++;
        Assert.AreEqual(administrator, IsAdministrator(account));
        Assert.Contains(account, Accounts);
        if (RefuseDelete) throw new InvalidOperationException(UiText.LocalInUse);
        Admins.Remove(account.Sid);
        if (KeepRegistration) { InvalidSid = account.Sid; return false; }
        return Accounts.Remove(account);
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
        _local.Accounts[0] = own with { Sid = "new-id" };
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
        Assert.IsFalse(state.Profiles.Single().Administrator);
        Assert.Throws<InvalidOperationException>(() => state.Create("Next", false, secret));
        Assert.AreEqual(1, _local.Created);
        _local.RefuseGrant = false;
        state.Select(state.Profiles.Single().Account);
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
        _local.InvalidSid = own.Sid;
        Assert.AreEqual(UiText.OwnerMismatch, Open().Problem);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EachRoleHasOneSlotAndItsOwnCredentialsAndReconnect(bool adminFirst)
    {
        var names = new Dictionary<string, string> { ["desktop"] = "Lin" };
        var vault = new AccountVault(sid =>
        {
            var key = sid ?? "desktop";
            return new(() => names.ContainsKey(key), () => Dummy(names[key]), c => names[key] = c.UserName, () => names.Remove(key));
        });
        var state = Open();
        using var a = Dummy("First");
        using var b = Dummy("Second");
        using var c = Dummy("Third");
        var first = state.Create("First", adminFirst, a);
        vault.For(state).Save(a);
        Assert.Throws<InvalidOperationException>(() => state.Create("Second", adminFirst, b));
        var second = state.Create("Second", !adminFirst, b);
        Assert.IsFalse(vault.For(state).HasSavedCredentials());
        vault.For(state).Save(b);
        Assert.IsFalse(state.CanCreate);
        Assert.Throws<InvalidOperationException>(() => state.Create("Third", false, c));
        Assert.Throws<InvalidOperationException>(() => state.ChangeRole(second, adminFirst));
        Assert.AreEqual(2, _local.Created);
        Assert.AreEqual(1, _local.Changes);
        Assert.IsTrue(state.Profiles[0].Administrator);
        foreach (var owner in new[] { first, second, state.Desktop })
        {
            _local.ChildSid = owner.Sid;
            state = Open();
            state.Require(owner, new(5));
            using var saved = state.Check(vault.For(state).Read());
            Assert.AreEqual(owner.Name, saved!.UserName);
            Assert.Throws<InvalidOperationException>(() => state.Select(first));
        }
    }

    /// <summary>删除任一类型后只释放该名额，同名重建也不能沿用旧密码。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DeleteReturnsToDesktopAndClearsOnlyTheSelectedSid(bool admin)
    {
        var state = Open();
        using var first = Dummy("One");
        using var second = Dummy("Two");
        var keep = state.Create("One", !admin, first);
        var remove = state.Create("Two", admin, second);
        HashSet<string?> saved = [null, keep.Sid, remove.Sid];
        var vault = new AccountVault(sid => new(() => saved.Contains(sid), () => throw new AssertFailedException(),
            _ => Assert.Fail(), () => saved.Remove(sid)));
        state.Delete(remove, admin, vault);
        Assert.AreEqual(state.Desktop, state.Selected);
        Assert.AreEqual(state.Desktop, Open().Selected);
        Assert.IsTrue(saved.SetEquals([null, keep.Sid]));
        Assert.AreEqual(keep, Open().Profiles.Single().Account);
        Assert.IsFalse(state.CanAssign(!admin));
        Assert.IsTrue(state.CanAssign(admin));
        var replacement = state.Create("Two", admin, second);
        Assert.AreNotEqual(remove.Sid, replacement.Sid);
        Assert.IsFalse(vault.For(state).HasSavedCredentials());
        state.Delete(replacement, admin, vault);
        state.Select(keep);
        state.Delete(keep, !admin, vault);
        Assert.IsEmpty(Open().Profiles);
        Assert.IsTrue(saved.SetEquals([null]));
    }

    /// <summary>确认期间变更所选身份、类型或会话时不能继续，也不能删除主桌面或同名新用户。</summary>
    [TestMethod]
    public void StaleOrOccupiedDeletionCannotReachWindowsOrCredentials()
    {
        var vault = new AccountVault(_ => throw new AssertFailedException());
        var state = Open();
        Assert.Throws<InvalidOperationException>(() => state.Delete(state.Desktop, false, vault));
        using var first = Dummy("One");
        var target = state.Create("One", false, first);
        void Rejected() => Assert.Throws<InvalidOperationException>(() => state.Delete(target, false, vault));
        _local.SelectedSid = state.Desktop.Sid;
        Rejected();
        _local.SelectedSid = target.Sid;
        _local.Admins.Add(target.Sid);
        Rejected();
        _local.Admins.Clear();
        _local.InvalidSid = target.Sid;
        Rejected();
        _local.InvalidSid = null;
        _local.ChildSid = target.Sid;
        state = Open();
        Rejected();
        state.Refresh(FakeAccounts.Main, FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active });
        Rejected();
        _local.ChildSid = null;
        state = Open();
        _local.Accounts[0] = target with { Sid = "replacement" };
        Rejected();
        Assert.AreEqual(0, _local.DeleteAttempts);
    }

    /// <summary>系统未删除时保留登录选择和凭据。已删除后即使登记写回失败也要尝试清理原密码。</summary>
    [TestMethod]
    public void DeleteFailureDistinguishesSystemRefusalFromIncompleteCleanup()
    {
        var state = Open();
        using var first = Dummy("One");
        var target = state.Create("One", false, first);
        int cleanup = 0;
        var vault = new AccountVault(sid => new(() => true, () => throw new AssertFailedException(), _ => Assert.Fail(), () =>
        {
            Assert.AreEqual(target.Sid, sid);
            cleanup++;
            throw new System.ComponentModel.Win32Exception();
        }));
        _local.RefuseDelete = true;
        Assert.AreEqual(UiText.LocalInUse, Assert.Throws<InvalidOperationException>(() => state.Delete(target, false, vault)).Message);
        Assert.AreEqual(target, Open().Selected);
        Assert.AreEqual(0, cleanup);
        _local.RefuseDelete = false;
        _local.KeepRegistration = true;
        var failure = Assert.Throws<InvalidOperationException>(() => state.Delete(target, false, vault));
        StringAssert.Contains(failure.Message, UiText.LocalDeleted);
        StringAssert.Contains(failure.Message, UiText.LocalRegistrationLeft);
        StringAssert.Contains(failure.Message, UiText.LocalCredentialLeft);
        Assert.AreEqual(1, cleanup);
        Assert.AreEqual(state.Desktop, Open().Selected);
        Assert.IsFalse(Open().CanCreate);
        Assert.Throws<InvalidOperationException>(() => state.Delete(target, false, vault));
        Assert.AreEqual(2, _local.DeleteAttempts);
    }

    [TestMethod]
    public void InvalidRegistrationCannotReleaseASlotOrHideAnotherSession()
    {
        var first = new LoginAccount("A", "admin", "test");
        var second = new LoginAccount("B", "standard", "test");
        _local.Accounts.Add(first);
        _local.InvalidSid = first.Sid;
        var state = Open();
        Assert.IsFalse(state.CanCreate);
        Assert.Throws<InvalidOperationException>(() => state.Select(first));
        _local.Accounts.Add(second);
        _local.ChildSid = second.Sid;
        Open().Require(second, new(5));
        _local.ChildSid = first.Sid;
        Assert.AreEqual(UiText.OwnerMismatch, Open().Problem);
    }

    /// <summary>用模拟会话和用户配置测试占用判定，不访问真实的 Windows 账户。</summary>
    [TestMethod]
    public void RejectOtherLoginsAndLoadedProfilesAndRequireCreationMarker()
    {
        var account = new LoginAccount("One", "id", "test");
        WindowsLocalAccounts.RequireUnused(account, [null, "Two"], ["id2"]);
        Assert.Throws<InvalidOperationException>(() => WindowsLocalAccounts.RequireUnused(account, ["ONE"], []));
        Assert.Throws<InvalidOperationException>(() => WindowsLocalAccounts.RequireUnused(account, [], ["id"]));
        Assert.Throws<InvalidOperationException>(() => WindowsLocalAccounts.RequireUnused(account, [], ["id_Classes"]));
        Assert.IsTrue(WindowsLocalAccounts.HasCreationMarker($"Sidetto {Guid.NewGuid():N}"));
        Assert.IsFalse(WindowsLocalAccounts.HasCreationMarker(null));
        Assert.IsFalse(WindowsLocalAccounts.HasCreationMarker("Sidetto " + new string('x', 32)));
    }

    [TestMethod]
    public void RegistrationSupportsOldPairsAndRejectsAmbiguousOwners()
    {
        static IReadOnlyList<LoginAccount> Parse(params string[] entries) => WindowsLocalAccounts.ParseRegistration("parent", entries);
        Assert.AreEqual("First", Parse("id1", "First").Single().Name);
        Assert.HasCount(2, Parse("id1", "First", "id2", "Second"));
        Assert.Throws<InvalidOperationException>(() => Parse("parent", "First"));
        Assert.Throws<InvalidOperationException>(() => Parse("id1", "First", "id1", "Second"));
        Assert.Throws<InvalidOperationException>(() => Parse("id1", "First", "id2", "first"));
        Assert.Throws<InvalidOperationException>(() => Parse("id1", "First", "id2"));
        Assert.Throws<InvalidOperationException>(() => Parse("id1", "First", "id2", "Second", "id3", "Third"));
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
