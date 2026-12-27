// 文件职责：用内存账户、会话、组和授权登记验证远程登录选项；不访问 Windows 账户、组、注册表或真实会话。
using Sidetto.Core.Sessions;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class RemoteLogonTests
{
    private static readonly LoginAccount Standard = new("Local", "standard-id", "test");
    private readonly FakeAccounts _local = new() { Accounts = { Standard }, SelectedSid = Standard.Sid };
    private bool _direct, _indirect, _marked;
    private int _writes;

    /// <summary>模拟跨进程保留的授权标记和实际组成员；可分别注入系统更改、登记及回读故障。</summary>
    private RemoteLogonGrant Open(SessionId? expected = null, Func<bool, bool>? update = null,
        Action<bool>? mark = null, Func<bool, bool>? membership = null) => new(
        () => RemoteLogonGrant.RequireStandard(_local, _local, Standard, expected, changing: true),
        membership ?? (includeIndirect => _direct || includeIndirect && _indirect),
        () => _marked,
        mark ?? (value => _marked = value),
        add =>
        {
            _writes++;
            if (update != null) return update(add);
            _direct = add;
            return true;
        });

    /// <summary>只有明确开关才改组，重开页面仍能识别自己的授权；转换账户类型不附带更改登录权。</summary>
    [TestMethod]
    public void ManagedMembershipSurvivesReopenAndRoleChange()
    {
        Assert.AreEqual(RemoteLogonState.Off, Open().Read());
        Assert.AreEqual(RemoteLogonState.Off, Open().Set(false));
        Assert.AreEqual(0, _writes);
        Assert.AreEqual(RemoteLogonState.Managed, Open().Set(true));
        Assert.AreEqual(RemoteLogonState.Managed, Open().Set(true));
        Assert.AreEqual(1, _writes);
        _local.Admins.Add(Standard.Sid);
        Assert.Throws<InvalidOperationException>(() => Open().Set(false));
        Assert.IsTrue(_direct && _marked);
        _local.Admins.Clear();
        Assert.AreEqual(RemoteLogonState.Off, Open().Set(false));
        Assert.AreEqual(2, _writes);
        Assert.IsFalse(_direct || _marked);
    }

    /// <summary>无论原来是直接成员还是间接成员，都不能认领或移除。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExistingMembershipIsNeverClaimed(bool direct)
    {
        _direct = direct;
        _indirect = !direct;
        Assert.AreEqual(RemoteLogonState.External, Open().Read());
        Assert.AreEqual(RemoteLogonState.External, Open().Set(true));
        var error = Assert.Throws<InvalidOperationException>(() => Open().Set(false));
        Assert.AreEqual(UiText.RemoteLogonExternal, error.Message);
        Assert.AreEqual(0, _writes);
        Assert.IsFalse(_marked);
    }

    /// <summary>Windows 报告已是成员时，不会把在查询和申请之间获得的权限记作自有。</summary>
    [TestMethod]
    public void ConcurrentExternalGrantCannotBeUndoneBySidetto()
    {
        var grant = Open(update: _ => { _direct = true; return false; });
        Assert.AreEqual(RemoteLogonState.External, grant.Set(true));
        Assert.Throws<InvalidOperationException>(() => Open().Set(false));
        Assert.IsFalse(_marked);
        Assert.IsTrue(_direct);
        Assert.AreEqual(1, _writes);
    }

    /// <summary>外部撤销会使旧标记失效，随后再添加的成员不再属于本应用。</summary>
    [TestMethod]
    public void ObservedRemovalInvalidatesTheOldGrant()
    {
        Open().Set(true);
        _direct = false;
        Assert.AreEqual(RemoteLogonState.Off, Open().Read());
        Assert.IsFalse(_marked);
        _direct = true;
        Assert.Throws<InvalidOperationException>(() => Open().Set(false));
        Assert.AreEqual(1, _writes);
    }

    /// <summary>撤销本应用授权后仍有间接权限，界面必须显示外部授权。</summary>
    [TestMethod]
    public void RemovingOurDirectMembershipPreservesIndirectAccess()
    {
        Open().Set(true);
        _indirect = true;
        Assert.AreEqual(RemoteLogonState.External, Open().Set(false));
        Assert.IsTrue(_indirect);
        Assert.IsFalse(_direct || _marked);
    }

    /// <summary>Windows 明确拒绝时不写入或清除标记；拒绝移除后可以重试。</summary>
    [TestMethod]
    public void RejectedGroupChangePreservesPreviousOwnership()
    {
        var refused = Open(update: _ => throw new InvalidOperationException(UiText.LocalAdminRequired));
        Assert.AreEqual(UiText.LocalAdminRequired, Assert.Throws<InvalidOperationException>(() => refused.Set(true)).Message);
        Assert.IsFalse(_direct || _marked);
        Open().Set(true);
        Assert.Throws<InvalidOperationException>(() => refused.Set(false));
        Assert.AreEqual(RemoteLogonState.Managed, Open().Read());
        Assert.AreEqual(RemoteLogonState.Off, Open().Set(false));
    }

    /// <summary>无法作废旧登记时不移出组，避免之后把其他管理员的授权误认作自己的。</summary>
    [TestMethod]
    public void InaccessibleRegistrationStopsRemovalBeforeGroupWrite()
    {
        Open().Set(true);
        var grant = Open(mark: _ => throw new UnauthorizedAccessException());
        Assert.Throws<UnauthorizedAccessException>(() => grant.Set(false));
        Assert.AreEqual(1, _writes);
        Assert.AreEqual(RemoteLogonState.Managed, Open().Read());
    }

    /// <summary>系统成功后登记或回读失败要报告部分成功，不自动撤销或重试改组。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void IncompleteGrantNeverTriggersAnAutomaticRollback(bool registrationFailure)
    {
        var grant = registrationFailure
            ? Open(mark: _ => throw new UnauthorizedAccessException())
            : Open(membership: _ => _writes == 0 ? false : throw new IOException());
        Assert.AreEqual(UiText.RemoteLogonPartial, Assert.Throws<InvalidOperationException>(() => grant.Set(true)).Message);
        Assert.AreEqual(1, _writes);
        Assert.IsTrue(_direct);
        Assert.AreEqual(RemoteLogonState.External, Open().Read());
    }

    /// <summary>断开、锁定的原会话仍可调整授权，无需强制注销；确认后会话消失、变化或换人则拒绝。</summary>
    [TestMethod]
    public void DisconnectedOwnerCanGrantOnlyForTheConfirmedSession()
    {
        _local.SelectedSid = _local.Desktop.Sid;
        _local.ChildSid = Standard.Sid;
        var original = FakeAccounts.Child.Id;
        RemoteLogonGrant.RequireStandard(_local, _local, Standard, null, changing: false);
        Assert.Throws<InvalidOperationException>(() => Open().Set(true));
        Assert.Throws<InvalidOperationException>(() => Open(new(8)).Set(true));
        Assert.AreEqual(RemoteLogonState.Managed, Open(original).Set(true));
        _local.ChildSid = _local.Desktop.Sid;
        Assert.Throws<InvalidOperationException>(() => Open(original).Set(false));
        _local.ChildSid = null;
        _local.SelectedSid = Standard.Sid;
        Assert.Throws<InvalidOperationException>(() => Open(original).Set(false));
        Assert.AreEqual(1, _writes);
    }

    /// <summary>无旧会话时不能对保存选择失败、身份不可验证、同名重建或确认中途变成管理员的账户授权。</summary>
    [TestMethod]
    public void ChangedSelectionIdentityOrRoleStopsBeforeWriting()
    {
        _local.SelectedSid = null;
        Assert.Throws<InvalidOperationException>(() => Open().Set(true));
        Assert.Throws<InvalidOperationException>(() =>
            RemoteLogonGrant.RequireStandard(_local, _local, _local.Desktop, null, changing: true));
        _local.SelectedSid = Standard.Sid;
        _local.InvalidSid = Standard.Sid;
        Assert.Throws<InvalidOperationException>(() => Open().Set(true));
        _local.InvalidSid = null;
        _local.Accounts[0] = Standard with { Sid = "replacement" };
        Assert.Throws<InvalidOperationException>(() => Open().Set(true));
        _local.Accounts[0] = Standard;
        var stale = Open(membership: _ => { _local.Admins.Add(Standard.Sid); return false; });
        Assert.Throws<InvalidOperationException>(() => stale.Set(true));
        Assert.AreEqual(0, _writes);
    }
}
