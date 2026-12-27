// 文件职责：用内存事件和连接通知重放标准账户重新连接后的锁屏，不读取系统日志或修改账户。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class UnlockFailureTests
{
    private static readonly LoginAccount Owner = new("Child", "standard", "test");
    private static readonly SessionSnapshot Locked = FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active };
    private static readonly DateTime Start = DateTime.UnixEpoch;
    private static readonly UnlockAttempt Attempt = new(1, new(new(1), Owner.Sid, Locked.Id), Owner, Start);
    private static readonly UnlockEvent Reconnect = new(Start.AddSeconds(1), 25, @"TEST\child", Locked.Id.Value);
    private static readonly UnlockEvent Denied = new(Start.AddSeconds(4), 4625, Owner.Qualified,
        Sid: Owner.Sid, LogonType: 7, Status: 0xC000015B, SubStatus: 0);

    /// <summary>跨通道按发生时间而非读取顺序匹配，要求精确的子会话和本机身份。</summary>
    [TestMethod]
    public void MatchOnlyTheOriginalReconnectAndOneUnlockFailure()
    {
        bool Match(params UnlockEvent[] events) => UnlockFailure.Matches(Attempt, Start.AddSeconds(5), events);
        Assert.IsTrue(Match(Denied, Reconnect));
        Assert.IsTrue(Match(Reconnect, Denied with { Sid = "S-1-0-0" }));
        Assert.IsFalse(Match(Denied));
        Assert.IsFalse(Match(Reconnect));
        Assert.IsFalse(Match(Reconnect with { Session = 9 }, Denied));
        Assert.IsFalse(Match(Reconnect with { User = @"domain\Child" }, Denied));
        Assert.IsFalse(Match(Reconnect with { Utc = Start.AddTicks(-1) }, Denied));
        Assert.IsFalse(Match(Reconnect, Denied with { Utc = Start.AddSeconds(6) }));
        Assert.IsFalse(Match(Reconnect, Denied with { Utc = Start }));
        Assert.IsFalse(Match(Reconnect, Denied with { Sid = "other" }));
        Assert.IsFalse(Match(Reconnect, Denied with { Sid = "S-1-0-0", User = @"domain\Child" }));
        Assert.IsFalse(Match(Reconnect, Reconnect, Denied));
        Assert.IsFalse(Match(Reconnect, Denied, Denied));
        Assert.IsFalse(Match(Reconnect, Denied, Denied with { Id = 4624 }));
        Assert.IsFalse(Match(Reconnect, Denied, Denied with { Status = 0xC000006A }));
        Assert.IsFalse(Match(Reconnect, Denied with { Status = 0xC000006D, SubStatus = 0xC000006A }));
        Assert.IsFalse(Match(Reconnect, Denied with { SubStatus = null }));
        foreach (uint type in new uint[] { 2, 3, 10 })
            Assert.IsFalse(Match(Reconnect, Denied with { LogonType = type }));
        Assert.IsFalse(UnlockFailure.Matches(Attempt, Start.AddMinutes(1), [Reconnect, Denied]));
    }

    private sealed class Transport : IConnectionTransport
    {
        public event Action<RdpPreviewNotice>? Notice;
        /// <summary>模拟同步建立传输，尚未完成解锁。</summary>
        public void Connect(SessionId? target, WindowsChildSessionCredentials? credentials, bool relativeMouse) =>
            Notice?.Invoke(new(RdpPreviewEvent.Connected));
        /// <summary>仅发送本次请求的登录回调。</summary>
        internal void Logon(int code) => Notice?.Invoke(new(RdpPreviewEvent.LogonNotice, code));
        /// <summary>模拟控件断开。</summary>
        public void Disconnect() => Notice?.Invoke(new(RdpPreviewEvent.Disconnected, 4));
        /// <summary>测试不读取 Windows 桌面。</summary>
        public SessionSnapshot Verify(SessionObservation? stable) => throw new AssertFailedException();
    }

    private readonly FakeAccounts _local = new() { ChildSid = Owner.Sid, SelectedSid = Owner.Sid };
    private readonly Transport _transport = new();
    private readonly List<long> _reports = [];
    private readonly List<UnlockAttempt> _reads = [];

    /// <summary>启动一次真实协调器的内存请求，默认模拟系统确认登录权限不足。</summary>
    private ConnectionCoordinator Begin(Func<CancellationToken, Task<bool>>? check = null)
    {
        _local.Accounts.Add(Owner);
        var result = new ConnectionCoordinator(new(_local), _local, _transport, _ => Assert.Fail(),
            checkUnlock: (attempt, token) =>
            {
                _reads.Add(attempt);
                return check?.Invoke(token) ?? Task.FromResult(true);
            });
        result.UnlockDenied += _reports.Add;
        result.Recheck();
        result.Submit(result.Begin(false), null, false);
        return result;
    }

    /// <summary>从已断开锁定变成已连接锁定时仍需核对，重复轮询和迟到的原生拒绝不能重复弹窗。</summary>
    [TestMethod]
    public void ReportsOnceOnlyForAnActiveLockedReconnect()
    {
        using var c = Begin();
        long id = c.State.Current!.Id;
        foreach (var snapshot in new[] { FakeAccounts.Child, Locked with { StateQueryError = 5 },
            Locked with { IsLocked = null }, Locked with { IsChildSession = false }, Locked with { Id = new(8) } })
            c.Observe(id, snapshot, false, false);
        Assert.IsEmpty(_reads);
        c.Observe(id, Locked, false, false);
        c.Observe(id, Locked, false, false);
        _transport.Logon(1385);
        Assert.AreEqual(Attempt.Target, _reads.Single().Target);
        Assert.AreEqual(Owner, _reads.Single().Owner);
        Assert.AreEqual(id, _reports.Single());
        Assert.IsTrue(c.IsUnlockDenied(id));
        c.Observe(id, Locked with { IsLocked = false }, true, false);
        c.Observe(id, Locked, false, false);
        _transport.Logon(1385);
        Assert.IsFalse(c.IsUnlockDenied(id));
        Assert.HasCount(1, _reports);
    }

    /// <summary>仅原生登录权错误可直接触发。错误密码不能被锁屏解释成权限不足。</summary>
    [TestMethod]
    [DataRow(1385, true)]
    [DataRow(unchecked((int)0xC000015B), true)]
    [DataRow(unchecked((int)0xC000006A), false)]
    [DataRow(0, false)]
    public void LogonNoticeStillRequiresTheLockedTarget(int code, bool denied)
    {
        using var c = Begin();
        long id = c.State.Current!.Id;
        _transport.Logon(code);
        Assert.IsEmpty(_reports);
        c.Observe(id, Locked, false, false);
        Assert.IsEmpty(_reads);
        Assert.AreEqual(denied, c.IsUnlockDenied(id));
        Assert.HasCount(denied ? 1 : 0, _reports);
        c.Recheck(); // 模拟重新读取时又已断开
        Assert.IsFalse(c.IsUnlockDenied(id));
    }

    /// <summary>首次连接、主桌面账户、独立管理员均不以此路径回查安全日志。</summary>
    [TestMethod]
    [DataRow("new")]
    [DataRow("desktop")]
    [DataRow("admin")]
    public void OtherConnectionsNeverStartTheProbe(string kind)
    {
        if (kind == "new") _local.ChildSid = null;
        if (kind == "desktop") _local.ChildSid = _local.Desktop.Sid;
        if (kind == "admin") _local.Admins.Add(Owner.Sid);
        using var c = Begin();
        if (kind == "new")
        {
            _local.ChildSid = Owner.Sid;
            c.Recheck();
        }
        c.Observe(c.State.Current!.Id, Locked, false, false);
        _transport.Logon(1385);
        Assert.IsEmpty(_reads);
        Assert.IsEmpty(_reports);
    }

    /// <summary>即使日志读取在请求变化后仍返回成功，结果也不能沿用到新连接或新身份。</summary>
    [TestMethod]
    [DataRow("replace")]
    [DataRow("disconnect")]
    [DataRow("ready")]
    [DataRow("admin")]
    [DataRow("owner")]
    [DataRow("password")]
    public void IgnoreTheResultAfterStateChanges(string change)
    {
        Action duringRead = () => Assert.Fail();
        CancellationToken pending = default;
        using var c = Begin(token =>
        {
            pending = token;
            duringRead();
            return Task.FromResult(true);
        });
        long id = c.State.Current!.Id;
        duringRead = () =>
        {
            switch (change)
            {
                case "replace": c.Submit(c.Begin(false), null, false); break;
                case "disconnect": _transport.Disconnect(); break;
                case "ready": c.Observe(id, Locked with { IsLocked = false }, true, false); break;
                case "admin": _local.Admins.Add(Owner.Sid); c.Recheck(); c.Observe(id, Locked, false, false); break;
                case "owner": _local.ChildSid = _local.Desktop.Sid; c.Recheck(); c.Observe(id, Locked, false, false); break;
                case "password": _transport.Logon(unchecked((int)0xC000006A)); break;
            }
        };
        c.Observe(id, Locked, false, false);
        Assert.HasCount(1, _reads);
        if (change is "replace" or "disconnect" or "ready") Assert.IsTrue(pending.IsCancellationRequested);
        Assert.IsFalse(c.IsUnlockDenied(id));
        Assert.IsEmpty(_reports);
    }
}
