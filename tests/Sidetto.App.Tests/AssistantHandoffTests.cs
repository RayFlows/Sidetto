// 文件职责：用独立的随机唤回事件模拟两种助手交接，不打开窗口、不查询会话或启动助手。
using System.IO.Pipes;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AssistantHandoffTests
{
    /// <summary>使用不存在于正式应用中的名称，当前测试与其他助手不会相互唤回。</summary>
    private static string NewName() => $@"Local\Sidetto.Tests.Assistant.{Guid.NewGuid():N}";

    private sealed class NoDesktopLauncher : IChildSessionProcessLauncher
    {
        /// <summary>跨账户绝不能退回通用的本机进程启动。</summary>
        public Task<IManagedChildProcess> StartAsync(SessionId targetSessionId, ChildProcessStartRequest request,
            CancellationToken cancellationToken = default) => throw new AssertFailedException();
    }

    /// <summary>真实状态循环连接临时本机管道，不启动程序。即使传入已授权状态也不能泄露给独立助手或接收恢复指令。</summary>
    [TestMethod]
    public async Task IndependentAssistantAutoStartsOnceAndRejectsRemoteRequests()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var cancel = deadline.Token;
        var account = new LoginAccount("independent", "sid-2", "test");
        var session = new SessionId(15);
        string name = "Sidetto.Tests.Assistant." + Guid.NewGuid().ToString("N");
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0, actions = 0;
        var link = new AssistantLink((message, level) =>
        {
            if (level == LogLevel.Error && message.Contains(UiText.AssistantIdentityError)) rejected.TrySetResult();
            if (message == string.Format(UiText.AssistantShown, session.Value)) opened.TrySetResult();
        }, new NoDesktopLauncher(), async (id, user, stop) =>
        {
            Interlocked.Increment(ref starts);
            Assert.AreEqual(session, id);
            Assert.AreEqual(account, user);
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(stop);
            return server;
        });
        var full = new AssistantStatus("ready", "UU", "ToDesk", true, true, true, true, "pause", "history");
        void Attach() => link.Attach(session, () => full, _ => actions++, account);
        try
        {
            Attach();
            Attach();
            await client.ConnectAsync(cancel);
            using var reader = new StreamReader(client, leaveOpen: true);
            var first = await AssistantProtocol.ReadAsync(reader, cancel);
            Assert.IsNotNull(first);
            Assert.AreEqual(new AssistantStatus("ready", "", "", false, false, false, false, "", ""), first);
            client.WriteByte(AssistantProtocol.Shown);
            await opened.Task.WaitAsync(cancel);
            Assert.IsTrue(link.Ready);
            link.RequestOpen();
            Attach();
            Assert.AreEqual(first with { OpenRequest = 1 }, await AssistantProtocol.ReadAsync(reader, cancel));
            client.WriteByte((byte)AssistantAction.RestoreUu);
            await rejected.Task.WaitAsync(cancel);
            Assert.IsFalse(link.Ready);
            Assert.AreEqual(1, starts);
            Assert.AreEqual(0, actions);
        }
        finally { await link.StopAsync(); }
    }

    /// <summary>双击仍唤回原窗口，主桌面核实后才交接；完成后同一入口唤回完整助手。</summary>
    [TestMethod]
    public void ManualWindowYieldsItsOnlyInstanceToTheVerifiedLink()
    {
        string name = NewName();
        using var manual = DesktopInstance.TryAcquire(name);
        Assert.IsNotNull(manual);
        using var opened = new AutoResetEvent(false);
        manual.Listen(() => opened.Set());
        int offers = 0;
        using var handoff = AssistantHandoff.Listen(name, AssistantMode.SameAccount,
            () => Interlocked.Increment(ref offers) == 1, action => action(), manual.Dispose);
        Assert.IsNotNull(handoff);
        using var duplicate = DesktopInstance.TryAcquire(name);
        Assert.IsNull(duplicate);
        Assert.IsTrue(opened.WaitOne(3000));
        Assert.AreEqual(0, offers);

        using var linked = AssistantHandoff.Acquire(name, CancellationToken.None);
        Assert.IsNotNull(linked);
        Assert.AreEqual(1, offers);
        Assert.IsFalse(opened.WaitOne(0));
        linked.Listen(() => opened.Set());
        using var repeated = DesktopInstance.TryAcquire(name);
        Assert.IsNull(repeated);
        Assert.IsTrue(opened.WaitOne(3000));
    }

    /// <summary>独立账户遇到手动窗口只唤回一次；即使存在同名交接监听也不能发出接管请求。</summary>
    [TestMethod]
    public void IndependentStartReusesManualWindowWithoutHandoff()
    {
        string name = NewName();
        using var manual = DesktopInstance.TryAcquire(name);
        Assert.IsNotNull(manual);
        using var opened = new AutoResetEvent(false);
        using var offer = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Handoff");
        manual.Listen(() => opened.Set());
        using var duplicate = AssistantHandoff.Acquire(name, CancellationToken.None, independent: true);
        Assert.IsNull(duplicate);
        Assert.IsTrue(opened.WaitOne(3000));
        Assert.IsFalse(offer.WaitOne(0));
    }

    /// <summary>单一通知不能替代主桌面的核验。取消等待后，简版仍持有原来的唤回入口。</summary>
    [TestMethod]
    public void MissingApprovalAndCanceledLaunchKeepTheManualInstance()
    {
        string name = NewName();
        using var manual = DesktopInstance.TryAcquire(name);
        Assert.IsNotNull(manual);
        using var stop = new CancellationTokenSource();
        int released = 0;
        using var handoff = AssistantHandoff.Listen(name, AssistantMode.SameAccount,
            () => { stop.Cancel(); return false; }, action => action(), () => Interlocked.Increment(ref released));
        Assert.ThrowsExactly<OperationCanceledException>(() => AssistantHandoff.Acquire(name, stop.Token));
        using var other = DesktopInstance.TryAcquireQuietly(name);
        Assert.IsNull(other);
        Assert.AreEqual(0, released);
    }

    /// <summary>独立账户和已连接的助手不接收让位通知，即使另一个进程声称已经核实也不能让它们退出。</summary>
    [TestMethod]
    [DataRow((int)AssistantMode.Independent)]
    [DataRow((int)AssistantMode.Linked)]
    public void OtherModesNeverOfferToReleaseTheWindow(int mode)
    {
        string name = NewName();
        using var existing = DesktopInstance.TryAcquire(name);
        Assert.IsNotNull(existing);
        using var handoff = AssistantHandoff.Listen(name, (AssistantMode)mode, () => true, action => action(), existing.Dispose);
        Assert.IsNull(handoff);
        using var stop = new CancellationTokenSource(100);
        Assert.ThrowsExactly<OperationCanceledException>(() => AssistantHandoff.Acquire(name, stop.Token));
        using var another = DesktopInstance.TryAcquireQuietly(name);
        Assert.IsNull(another);
    }

    /// <summary>未打开简版时直接成为唯一实例，已取消的启动不占用窗口入口。</summary>
    [TestMethod]
    public void CanceledStartDoesNotPreventNormalLaunch()
    {
        string name = NewName();
        Assert.ThrowsExactly<OperationCanceledException>(() => AssistantHandoff.Acquire(name, new(true)));
        using var linked = AssistantHandoff.Acquire(name, CancellationToken.None);
        Assert.IsNotNull(linked);
        using var duplicate = DesktopInstance.TryAcquireQuietly(name);
        Assert.IsNull(duplicate);
    }

    /// <summary>主桌面的首条状态和撤销授权分两条发送。说明里有换行也不会截断，关闭后不保留旧状态。</summary>
    [TestMethod]
    public async Task StatusStreamCarriesRevocationAndEndsWithoutReplayingAnEarlierGrant()
    {
        var initial = new AssistantStatus("connected", "UU", "", true, true, false, true, "", "one\ntwo", OpenRequest: 1);
        var revoked = initial with { Authorized = false, CanRestoreUu = false, Automatic = false };
        using var data = new MemoryStream();
        using (var writer = new StreamWriter(data, leaveOpen: true))
        {
            await AssistantProtocol.WriteAsync(writer, initial, CancellationToken.None);
            await AssistantProtocol.WriteAsync(writer, revoked, CancellationToken.None);
        }
        data.Position = 0;
        using var reader = new StreamReader(data);
        Assert.AreEqual(initial, await AssistantProtocol.ReadAsync(reader));
        Assert.AreEqual(revoked, await AssistantProtocol.ReadAsync(reader));
        Assert.IsNull(await AssistantProtocol.ReadAsync(reader));
    }
}
