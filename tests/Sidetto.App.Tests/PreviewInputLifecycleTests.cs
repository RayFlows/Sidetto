/*
 * 文件职责：在受控的消息队列中复现快捷键换绑、鼠标快速切换与代理迟到回调。
 * 隔离边界：不创建子会话，不注册真实热键，不改变本机指针或发送输入。
 */
using Sidetto.Core.Sessions;
using Sidetto.Input;

namespace Sidetto.App.Tests;

/// <summary>验证两个输入模块各自拥有、取消并释放自己的异步订阅。</summary>
[TestClass]
public sealed class PreviewInputLifecycleTests
{
    private readonly UiQueue _ui = new();
    private SynchronizationContext? _original;

    /// <summary>安装可按需派发回调的测试队列，模拟窗口消息延迟。</summary>
    [TestInitialize]
    public void SetUp()
    {
        _original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_ui);
    }

    /// <summary>恢复测试运行器自己的同步上下文。</summary>
    [TestCleanup]
    public void TearDown() => SynchronizationContext.SetSynchronizationContext(_original);

    /// <summary>旧会话已排队的按键和就绪回执，即便按键组合相同也不能作用于新会话。</summary>
    [TestMethod]
    public void QueuedShortcutDoesNotCrossConnections()
    {
        var listeners = new List<(Action Press, Action Ready, CancellationToken Token)>();
        var target = new SessionInputTarget(new(2), 1, null);
        var binding = new ChildShortcutBinding(() => target, (_, keys, press, ready, token) =>
        {
            listeners.Add((() => press(keys[0]), () => ready(keys), token));
            return Task.Delay(Timeout.Infinite, token);
        });
        int presses = 0;
        binding.Pressed += _ => presses++;
        binding.Sync(target, Keys.F6);
        binding.Sync(target, Keys.F6);
        Assert.HasCount(1, listeners);
        listeners[0].Ready();
        listeners[0].Press();
        target = target with { Session = new(3) };
        binding.Sync(target, Keys.F6);
        Assert.IsTrue(listeners[0].Token.IsCancellationRequested);
        _ui.Drain();
        Assert.IsEmpty(binding.Registered);
        Assert.AreEqual(0, presses);

        listeners[1].Ready();
        listeners[1].Press();
        _ui.Drain();
        Assert.AreEqual(Keys.F6, binding.Registered.Single());
        Assert.AreEqual(1, presses);
        binding.Sync(target, Keys.F7);
        listeners[2].Ready();
        _ui.Drain();
        Assert.AreEqual(Keys.F7, binding.Registered.Single());
        binding.Sync(null, Keys.F7);
        _ui.Drain();
        Assert.IsEmpty(binding.Registered);
        Assert.IsTrue(listeners.All(listener => listener.Token.IsCancellationRequested));
        Assert.IsNull(binding.Error);
    }

    /// <summary>同一订阅只有一个组合冲突时，另外两个仍按各自键值送达。未注册的信号直接丢弃。</summary>
    [TestMethod]
    public void PartialRegistrationKeepsAvailableChords()
    {
        var received = new List<Keys>();
        var target = new SessionInputTarget(new(2), 1, null);
        var binding = new ChildShortcutBinding(() => target, (_, keys, press, ready, token) =>
        {
            ready([keys[0], keys[2]]);
            foreach (Keys key in keys) press(key);
            return Task.Delay(Timeout.Infinite, token);
        });
        binding.Pressed += received.Add;
        binding.Sync(target, Keys.F6, Keys.F7, Keys.F8);
        _ui.Drain();
        CollectionAssert.AreEqual(new[] { Keys.F6, Keys.F8 }, received);
        Assert.Contains("F7", binding.Error!);
        binding.Stop();
    }

    /// <summary>重复轮询不能反复注册已失败的组合，清空或换键后才允许下一次尝试。</summary>
    [TestMethod]
    public void ShortcutFailureIsReportedOncePerBinding()
    {
        int attempts = 0;
        var target = new SessionInputTarget(new(2), 1, null);
        var binding = new ChildShortcutBinding(() => target, (_, _, _, _, _) =>
        {
            attempts++;
            return Task.FromException(new InvalidOperationException("组合冲突"));
        });
        binding.Sync(target, Keys.F6);
        binding.Sync(target, Keys.F6);
        Assert.AreEqual(1, attempts);
        Assert.Contains("组合冲突", binding.Error!);
        binding.Sync(target, Keys.None);
        Assert.IsNull(binding.Error);
        binding.Sync(target, Keys.F6);
        Assert.AreEqual(2, attempts);
        binding.Stop();
    }

    /// <summary>管理员和标准独立账户共用三项通知。失焦、观看和同号重连的迟到通知不能误触当前操作。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void IndependentShortcutDispatchRequiresTheCurrentFocusedRequest(bool administrator)
    {
        var account = new LoginAccount("Child", "S-1-5-21-101-102-103-1002", "test");
        var local = new FakeAccounts { ChildSid = account.Sid };
        local.Accounts.Add(account);
        if (administrator) local.Admins.Add(account.Sid);
        var accounts = new SessionAccounts(local);
        accounts.Refresh(FakeAccounts.Main, FakeAccounts.Child);
        var session = FakeAccounts.Child.Id;
        var link = new SessionConnection();
        bool focused = true, installed = false;
        SessionInputTarget? Target(bool subscribe) =>
            SessionInputTarget.Resolve(link, accounts, account, session, installed, subscriptionOnly: subscribe);
        var listeners = new List<(SessionInputTarget Target, Action<Keys> Press, CancellationToken Token)>();
        var binding = new ChildShortcutBinding(() => focused ? Target(false) : null, (target, keys, press, ready, stop) =>
        {
            listeners.Add((target, press, stop));
            ready(keys);
            return Task.Delay(Timeout.Infinite, stop);
        });
        var received = new List<Keys>();
        binding.Pressed += received.Add;
        Keys[] keys = [SettingsHotkey.Default, SettingsHotkey.WatchModeDefault, SettingsHotkey.GameMouseDefault];
        void Sync() => binding.Sync(Target(true), keys[0], keys[1], keys[2]);
        long first = link.Begin(accounts.Binding, false);
        link.Observe(first, accounts.Binding, true, false, false);
        Sync();
        Assert.IsEmpty(listeners);
        installed = true;
        Sync();
        var current = listeners.Single();
        Assert.AreEqual(account.Sid, current.Target.Agent()!.User.Value);
        foreach (var key in keys) current.Press(key);
        _ui.Drain();
        CollectionAssert.AreEqual(keys, received);
        received.Clear();
        current.Press(keys[1]);
        focused = false;
        _ui.Drain();
        focused = true;
        current.Press(keys[2]);
        link.SetWatch(first, true);
        Sync();
        _ui.Drain();
        Assert.HasCount(1, listeners);
        Assert.HasCount(3, binding.Registered);
        link.SetWatch(first, false);
        current.Press(keys[0]);
        long next = link.Begin(accounts.Binding, false);
        link.Observe(next, accounts.Binding, true, false, false);
        _ui.Drain();
        Assert.IsEmpty(received);
        Sync();
        Assert.IsTrue(current.Token.IsCancellationRequested);
        Assert.AreEqual(next, listeners[1].Target.Request);
        listeners[1].Press(keys[0]);
        _ui.Drain();
        Assert.AreEqual(keys[0], received.Single());
        listeners[1].Press(keys[2]);
        link.Cancel(next);
        Sync();
        _ui.Drain();
        Assert.HasCount(1, received);
        Assert.IsTrue(listeners.All(item => item.Token.IsCancellationRequested));
        Assert.IsEmpty(binding.Registered);
    }

    /// <summary>同一目标重复同步只建一条通道；关闭后旧握手和迟到错误不能影响新代理。</summary>
    [TestMethod]
    public void MouseHandshakeAndCompletionBelongToOneChannel()
    {
        var channels = new List<Channel>();
        var controller = new GameMouseController(_ =>
        {
            var channel = new Channel();
            channels.Add(channel);
            return channel;
        });
        int starts = 0, failures = 0;
        controller.Started += () => starts++;
        controller.Failed += _ => failures++;
        var first = new SessionInputTarget(new(2), 1, null);
        controller.Sync(first);
        controller.Sync(first);
        Assert.HasCount(1, channels);
        controller.Sync(null);
        controller.Sync(first);
        channels[0].Handshake.SetResult();
        _ui.Drain();
        Assert.AreEqual(0, starts);
        channels[1].Handshake.SetResult();
        _ui.Drain();
        Assert.AreEqual(1, starts);
        controller.Sync(first with { Session = new(3) });
        channels[1].End.SetException(new IOException("旧代理已退出"));
        _ui.Drain();
        Assert.AreSame(channels[2], controller.Channel);
        Assert.AreEqual(0, failures);
        channels[2].Handshake.SetException(new IOException("当前握手失败"));
        _ui.Drain();
        Assert.IsNull(controller.Channel);
        Assert.AreEqual(1, failures);
        controller.Stop();
        Assert.IsTrue(channels.All(channel => channel.Disposals == 1));
    }

    /// <summary>相同会话号的重新连接、账户变化都会关闭旧管道。观看和锁屏期间不得请求新代理。</summary>
    [TestMethod]
    public void LiveMouseRequiresTheVerifiedRequestAndAccount()
    {
        var local = new FakeAccounts { ChildSid = "child" };
        var user = new LoginAccount("Child", "child", "test");
        local.Accounts.Add(user);
        var accounts = new SessionAccounts(local);
        accounts.Refresh(FakeAccounts.Main, FakeAccounts.Child);
        var link = new SessionConnection();
        var session = FakeAccounts.Child.Id;
        var opened = new List<(SessionInputTarget Target, Channel Channel)>();
        var controller = new GameMouseController(target =>
        {
            var channel = new Channel();
            opened.Add((target, channel));
            return channel;
        });
        SessionInputTarget? Target() => SessionInputTarget.Resolve(link, accounts, accounts.Selected, session, true);
        long request = link.Begin(accounts.Binding, false);
        Assert.IsNull(Target());
        link.Observe(request, accounts.Binding, true, false, false);
        Assert.IsNull(SessionInputTarget.Resolve(link, accounts, user, session, false));
        Assert.IsNull(SessionInputTarget.Resolve(link, accounts, user, new(9), true));
        Assert.IsNull(SessionInputTarget.Resolve(link, accounts, local.Desktop, session, true));
        controller.Sync(Target());
        Assert.AreEqual(user, opened.Single().Target.Independent);
        long next = link.Begin(accounts.Binding, false);
        link.Observe(next, accounts.Binding, true, false, false);
        controller.Sync(Target());
        Assert.AreEqual(1, opened[0].Channel.Disposals);
        Assert.AreEqual(next, opened[1].Target.Request);
        link.SetWatch(next, true);
        controller.Sync(Target());
        Assert.IsNull(controller.Channel);
        link.SetWatch(next, false);
        controller.Sync(Target());
        Assert.HasCount(3, opened);
        link.Observe(next, accounts.Binding, false, true, false);
        controller.Sync(Target());
        Assert.IsNull(controller.Channel);
        local.ChildSid = local.Desktop.Sid;
        accounts.Refresh(FakeAccounts.Main, FakeAccounts.Child);
        Assert.IsNull(Target());
        long desktop = link.Begin(accounts.Binding, false);
        link.Observe(desktop, accounts.Binding, true, false, false);
        controller.Sync(Target());
        Assert.IsNull(opened[3].Target.Independent);
        controller.Stop();
        Assert.IsTrue(opened.All(item => item.Channel.Disposals == 1));
    }

    /// <summary>通过手动派发将异步通知的先后关系变成确定的测试输入。</summary>
    private sealed class UiQueue : SynchronizationContext
    {
        private readonly Queue<Action> _pending = new();

        /// <summary>暂存代理回调，不立即执行。</summary>
        public override void Post(SendOrPostCallback d, object? state) => _pending.Enqueue(() => d(state));

        /// <summary>按到达顺序执行待处理的全部回调。</summary>
        internal void Drain()
        {
            while (_pending.TryDequeue(out var callback)) callback();
        }
    }

    /// <summary>由用例控制握手与完成信号，禁止接触实际输入设备。</summary>
    private sealed class Channel : IGameMouseChannel
    {
        internal TaskCompletionSource Handshake { get; } = new();
        internal TaskCompletionSource End { get; } = new();
        internal int Disposals { get; private set; }
        public Task Ready => Handshake.Task;
        public Task Completion => End.Task;

        /// <summary>该场景不应取得实际鼠标捕获。</summary>
        public void Capture(Form owner, Control preview) => Assert.Fail("未请求捕获");

        /// <summary>该场景不应收到原始输入。</summary>
        public void Read(nint rawInput) => Assert.Fail("未发送输入");

        /// <summary>该场景不应改变实际光标状态。</summary>
        public void Release() => Assert.Fail("未捕获光标");

        /// <summary>记录释放次数，保留由用例触发迟到回调的能力。</summary>
        public void Dispose() => Disposals++;
    }
}
