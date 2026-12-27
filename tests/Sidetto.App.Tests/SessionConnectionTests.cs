// 文件职责：用内存账户与替代的消息源模拟请求取消、会话复用、锁定和迟到的控件通知。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class SessionConnectionTests
{
    private readonly SessionConnection _session = new();
    private static SessionBinding Target => new(new(1), "independent", new(5));

    /// <summary>没有任何窗口或 Windows 调用；保留发请求时的回调，允许断开后再送达。</summary>
    private Action<RdpPreviewEvent> Request(SessionBinding binding, bool watch = false)
    {
        long id = _session.Begin(binding, watch);
        return kind => _session.Receive(id, new(kind));
    }

    /// <summary>准备期间新建、注销或换账户均须重选。同步重入、过期及取消的请求都不应交给控件。</summary>
    [TestMethod]
    public void SubmitChecksTheOriginalBindingAndSendsAtMostOnce()
    {
        var fresh = Target with { Child = null };
        int sent = 0;
        void Send() => sent++;
        long first = _session.Begin(fresh, false);
        _session.Observe(first, Target, false, null, false);
        Assert.ThrowsExactly<InvalidOperationException>(() => _session.Submit(first, Target, Send));
        long id = _session.Begin(Target, true);
        Assert.ThrowsExactly<InvalidOperationException>(() => _session.Submit(first, Target, Send));
        foreach (var other in new[] { fresh, Target with { Child = new(7) }, Target with { Parent = new(2) },
            Target with { Sid = "other" } })
            Assert.ThrowsExactly<InvalidOperationException>(() => _session.Submit(id, other, Send));
        _session.Submit(id, Target, () =>
        {
            Send();
            Assert.ThrowsExactly<InvalidOperationException>(() => _session.Submit(id, Target, Send));
        });
        long next = _session.Begin(Target, false);
        _session.Cancel(next);
        Assert.ThrowsExactly<InvalidOperationException>(() => _session.Submit(next, Target, Send));
        Assert.AreEqual(1, sent);
    }

    [TestMethod]
    public void LateSuccessAndCancellationCannotAffectTheSameSessionReconnected()
    {
        var old = Request(Target, true);
        long id = _session.Current!.Id;
        old(RdpPreviewEvent.Disconnected);
        var current = Request(Target);
        var next = _session.Current!;
        Assert.AreNotEqual(id, next.Id);
        old(RdpPreviewEvent.LoginComplete);
        old(RdpPreviewEvent.FatalError);
        _session.Cancel(id);
        _session.Observe(id, Target, true, false, true);
        Assert.AreEqual(next, _session.Current);
        current(RdpPreviewEvent.LoginComplete);
        Assert.IsFalse(_session.CanOperate(next.Id, Target));
        _session.Observe(next.Id, Target, true, false, false);
        Assert.IsTrue(_session.CanOperate(next.Id, Target));
        Assert.IsFalse(_session.CanOperate(id, Target));
    }

    [TestMethod]
    public void RejectedDisconnectKeepsWatchAndRetryCannotEndAReentrantRequest()
    {
        var notify = Request(Target, true);
        long id = _session.Current!.Id;
        _session.Observe(id, Target, true, false, true);
        Assert.ThrowsExactly<IOException>(() => _session.Disconnect(() =>
        {
            Assert.IsFalse(_session.CanOperate(id, Target));
            throw new IOException("refused");
        }));
        Assert.IsTrue(_session.CanOperate(id, Target) && _session.Current.Watching);
        Assert.IsFalse(_session.Disconnect(() =>
        {
            notify(RdpPreviewEvent.Disconnected);
            Assert.IsTrue(_session.Disconnecting);
            Request(Target);
            Assert.IsFalse(_session.Disconnecting);
        }));
        Assert.IsTrue(_session.Current.Active);
        Assert.AreNotEqual(id, _session.Current.Id);
        Assert.IsTrue(_session.Disconnect(() => { }));
        Assert.IsFalse(_session.Current.Active);
    }

    [TestMethod]
    public void VerifiedChildCanLockAndUnlockWithoutLeakingIntentIntoNextLogin()
    {
        var changes = new List<ConnectionSnapshot>();
        _session.Changed += changes.Add;
        var notify = Request(Target with { Child = null }, true);
        long id = _session.Current!.Id;
        notify(RdpPreviewEvent.Connected);
        notify(RdpPreviewEvent.LoginComplete);
        _session.Observe(id, Target, true, false, true);
        _session.Observe(id, Target, true, false, true);
        Assert.AreEqual(4, changes.Count);
        Assert.IsTrue(changes[^1].Watching);
        _session.Observe(id, Target, false, true, false);
        Assert.IsTrue(changes[^1].WatchRequested && changes[^1].Locked == true);
        Assert.IsFalse(changes[^1].Watching || _session.CanOperate(id, Target));
        _session.Observe(id, Target, true, false, true);
        _session.SetWatch(id, false);
        Assert.IsFalse(changes[^1].WatchRequested);
        _session.Cancel(id);
        notify(RdpPreviewEvent.LoginComplete);
        Assert.IsFalse(changes[^1].Active);
        Request(Target with { Sid = "other" });
        Assert.IsFalse(changes[^1].WatchRequested);
    }

    [TestMethod]
    public void AccountSwitchLogoffOrReplacedParentRetiresPendingOperations()
    {
        foreach (var changed in new[] { Target with { Parent = new(2) }, Target with { Child = null },
            Target with { Child = new(7) }, Target with { Sid = "another" } })
        {
            var late = Request(Target);
            long id = _session.Current!.Id;
            _session.Observe(id, Target, true, false, false);
            Assert.IsFalse(_session.CanOperate(id, changed));
            _session.Observe(id, changed, true, false, false);
            late(RdpPreviewEvent.LoginComplete);
            Assert.IsFalse(_session.Current!.Active || _session.CanOperate(id, Target));
        }
    }

    /// <summary>同一时刻只有一个在途读取。用户切换账户后，旧结果与旧异常均不再送达界面。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SupersededBackgroundReadsCannotReplaceANewerOwner(bool fail)
    {
        var local = new FakeAccounts();
        var monitor = new LatestRead<SessionObservation>();
        var accounts = new SessionAccounts(local);
        using var resume = new ManualResetEventSlim();
        var pending = monitor.ReadAsync(() =>
        {
            if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            if (fail) throw new IOException();
            return accounts.Inspect(local);
        });
        Assert.IsNull(await monitor.ReadAsync(() => throw new AssertFailedException()));
        monitor.Invalidate();
        resume.Set();
        Assert.IsNull(await pending);
        var current = await monitor.ReadAsync(() => accounts.Inspect(local));
        Assert.IsNotNull(current);
        accounts.Apply(current.Accounts);
        Assert.IsTrue(accounts.Access.DesktopAgent);
    }

    /// <summary>界面主动刷新不排长队，丢弃正在读的旧归属（包括异常），只补读一次。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ManualRefreshCoalescesAndReadsTheNewOwnerOnce(bool fail)
    {
        var local = new FakeAccounts();
        var monitor = new LatestRead<SessionObservation>();
        var accounts = new SessionAccounts(local);
        using var resume = new ManualResetEventSlim();
        int count = 0;
        SessionObservation Read()
        {
            if (++count == 1)
            {
                if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                if (fail) throw new IOException();
                return accounts.Inspect(local);
            }
            local.ChildSid = local.Desktop.Sid;
            return accounts.Inspect(local);
        }
        var pending = monitor.ReadAsync(Read);
        Assert.IsNull(await monitor.ReadAsync(Read, refresh: true));
        Assert.IsNull(await monitor.ReadAsync(Read, refresh: true));
        Assert.IsNull(await monitor.ReadAsync(Read));
        resume.Set();
        var current = await pending;
        Assert.AreEqual(FakeAccounts.Child.Id, current?.Accounts.Existing);
        Assert.AreEqual(2, count);
    }

    /// <summary>等待期间从主桌面切到两个不同账户时，只执行最后一份绑定到目标账户的读取。</summary>
    [TestMethod]
    public async Task RefreshReplacesTheReadDelegateAndKeepsNewErrors()
    {
        using var resume = new ManualResetEventSlim();
        var reader = new LatestRead<string>();
        var pending = reader.ReadAsync(() =>
        {
            if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            throw new IOException("stale");
        });
        Assert.IsNull(await reader.ReadAsync(() => throw new AssertFailedException(), refresh: true));
        Assert.IsNull(await reader.ReadAsync(() => "last", refresh: true));
        resume.Set();
        Assert.AreEqual("last", await pending);
        await Assert.ThrowsExactlyAsync<IOException>(() => reader.ReadAsync(() => throw new IOException("current")));
        Assert.AreEqual("again", await reader.ReadAsync(() => "again"));
    }

    private sealed class TestTransport : IConnectionTransport
    {
        public event Action<RdpPreviewNotice>? Notice;
        internal Action<RdpPreviewNotice>? Callback => Notice;
        internal readonly List<SessionId?> Targets = [];
        internal bool RefuseDisconnect;
        internal Func<SessionSnapshot>? ReadDesktop;
        public SessionSnapshot Verify(SessionObservation? stable) => ReadDesktop?.Invoke() ??
            throw new AssertFailedException("未安排本次桌面核验");
        public void Connect(SessionId? target, WindowsChildSessionCredentials? credentials, bool relativeMouse)
        {
            Targets.Add(target);
            Notice?.Invoke(new(RdpPreviewEvent.Connecting));
        }
        public void Disconnect()
        {
            if (RefuseDisconnect) throw new IOException();
            Notice?.Invoke(new(RdpPreviewEvent.Disconnected, 3));
        }
    }

    /// <summary>原生控件与 Windows 报告不同编号、锁定、核验期间重新连接时，均不能进入桌面。</summary>
    [TestMethod]
    public void DesktopVerificationRejectsStaleBindingAndReentrancy()
    {
        var local = new FakeAccounts();
        var transport = new TestTransport();
        using var coordinator = new ConnectionCoordinator(new(local), local, transport, _ => Assert.Fail());
        coordinator.Recheck();
        coordinator.Begin(false);
        var ready = FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active, IsLocked = false };
        transport.ReadDesktop = () => ready;
        Assert.IsNull(coordinator.VerifyDesktop(null).Target);
        local.ChildSid = local.Desktop.Sid;
        coordinator.Recheck();
        Assert.AreEqual(ready.Id, coordinator.VerifyDesktop(null).Target);
        long first = coordinator.State.Current!.Id;
        coordinator.Observe(first, ready, true, false);
        transport.ReadDesktop = () => ready with { Id = new(8) };
        Assert.IsNull(coordinator.VerifyDesktop(null).Target);
        transport.ReadDesktop = () => ready with { IsLocked = true };
        Assert.IsNull(coordinator.VerifyDesktop(null).Target);
        transport.ReadDesktop = () => { coordinator.Begin(false); return ready; };
        Assert.IsNull(coordinator.VerifyDesktop(null).Target);
        coordinator.Observe(first, ready, true, false);
        Assert.AreEqual(ConnectionPhase.Requested, coordinator.State.Current!.Phase);
    }

    /// <summary>直接驱动生产协调器。事件可在 Connect 返回前送达，旧回调和已释放的回调均不可更新界面。</summary>
    [TestMethod]
    public void CoordinatorBindsBeforeSubmitAndRetiresOnlyTheAcceptedDisconnect()
    {
        var local = new FakeAccounts();
        var transport = new TestTransport();
        var events = new List<RdpPreviewEvent>();
        using var coordinator = new ConnectionCoordinator(new(local), local, transport, _ => Assert.Fail());
        coordinator.Notice += (notice, _) => events.Add(notice.Kind);
        coordinator.Failure += _ => Assert.Fail();
        coordinator.Recheck();
        long first = coordinator.Begin(true);
        var previous = transport.Callback!;
        coordinator.Submit(first, null, false);
        Assert.AreEqual(RdpPreviewEvent.Connecting, events.Single());
        transport.RefuseDisconnect = true;
        Assert.ThrowsExactly<IOException>(() => coordinator.Disconnect());
        Assert.IsTrue(coordinator.State.Current!.Active && coordinator.State.Current.WatchRequested);
        transport.RefuseDisconnect = false;
        Assert.IsTrue(coordinator.Disconnect());
        Assert.IsFalse(coordinator.State.Current.Active);
        local.ChildSid = local.Desktop.Sid;
        coordinator.Recheck();
        long next = coordinator.Begin(false);
        coordinator.Submit(next, null, false);
        previous(new(RdpPreviewEvent.FatalError));
        Assert.AreEqual(next, coordinator.State.Current.Id);
        Assert.IsTrue(coordinator.State.Current.Active);
        Assert.IsNull(transport.Targets[0]);
        Assert.AreEqual(FakeAccounts.Child.Id, transport.Targets[1]);
        var last = transport.Callback!;
        coordinator.Dispose();
        Assert.IsNull(transport.Callback);
        last(new(RdpPreviewEvent.LoginComplete));
        CollectionAssert.AreEqual(new[] { RdpPreviewEvent.Connecting, RdpPreviewEvent.Disconnected, RdpPreviewEvent.Connecting }, events);
    }

    /// <summary>确认期间即使会话号不变，换了 SID 也不能提交或注销。恢复原目标后才可显式注销。</summary>
    [TestMethod]
    public void CoordinatorRechecksTheOwnerBeforeConnectAndSignOut()
    {
        var local = new FakeAccounts { ChildSid = "independent" };
        var owner = new LoginAccount("Other", "independent", "test");
        local.Accounts.Add(owner);
        var transport = new TestTransport();
        var signedOut = new List<SessionId>();
        using var coordinator = new ConnectionCoordinator(new(local), local, transport, signedOut.Add);
        coordinator.Recheck();
        long id = coordinator.Begin(false);
        local.ChildSid = local.Desktop.Sid;
        Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.Submit(id, null, false));
        Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.SignOut(owner, FakeAccounts.Child.Id));
        Assert.AreEqual(0, transport.Targets.Count + signedOut.Count);
        local.ChildSid = owner.Sid;
        coordinator.SignOut(owner, FakeAccounts.Child.Id);
        Assert.AreEqual(FakeAccounts.Child.Id, signedOut.Single());
        Assert.IsFalse(coordinator.State.Current!.Active);
    }
}
