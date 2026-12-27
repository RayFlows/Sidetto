// 文件职责：用脱敏的 Windows 事件重放初始化中断和独立账户登录前被拒绝，防止把别的请求归到本次点击。
namespace Sidetto.App.Tests;

[TestClass]
public sealed class ChildConnectionFailureTests
{
    private static readonly Guid First = Guid.NewGuid(), Other = Guid.NewGuid();
    private const string Listener = "7A78855482A04FA781DC";
    private static readonly ListenerEvent Start = new(First, 65, Listener + "#12");
    private static readonly ListenerEvent Policy = new(First, 72, "SendPolicyData");
    private static readonly ListenerEvent Denied = new(First, 226, "RDP_SEC", 0x80070005);

    /// <summary>现场先接受连接，再在 PreCreate 出错。会话管理器须记录同一活动、同一阶段和错误码。</summary>
    [TestMethod]
    public void SessionInitializationRequiresBothChannelsAndNoSuccessfulAllocation()
    {
        var accept = new ListenerEvent(First, 72, "AcceptConnection");
        var prepare = new ListenerEvent(First, 72, "PreCreate");
        var error = new ListenerEvent(First, 67, Start.Value, 0x80070016);
        var transition = new ListenerEvent(First, 36, "EvCsrInitialized", 0x80070016);
        bool Match(params ListenerEvent[] records) => ChildConnectionFailure.MatchesInitialization(records);
        Assert.IsTrue(Match(Start, Policy, accept, new(Other, 65, "RDP-Tcp#1"), prepare, error, transition));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, accept, prepare, error, transition]));
        Assert.IsFalse(Match(Start, accept, prepare, error));
        Assert.IsFalse(Match(Start, accept, prepare, transition));
        Assert.IsFalse(Match(Start, accept, prepare, error, transition with { Activity = Other }));
        Assert.IsFalse(Match(Start, accept, prepare, error, transition with { Value = "Other" }));
        Assert.IsFalse(Match(Start, accept, prepare, error, transition with { Error = 0x80070005 }));
        Assert.IsFalse(Match(Start, accept, prepare, error with { Value = Listener + "#1" }, transition));
        Assert.IsFalse(Match(Start, accept, error, prepare, transition));
        Assert.IsFalse(Match(Start, accept, prepare, new(First, 66, ""), error, transition));
        Assert.IsFalse(Match(Start, accept, prepare, new(First, 72, "OnReady"), error, transition));
        Assert.IsFalse(Match(Start, accept, prepare, error, transition, new(Other, 65, Listener)));
        Assert.IsFalse(Match(Start, Policy, Denied));
    }

    /// <summary>实测第一次查询时日志为空，第二次才读到同一次连接的完整记录。不能把时间范围扩大到后续点击。</summary>
    [TestMethod]
    public async Task DelayedListenerEventsAreReadAgainWithinOriginalWindow()
    {
        var start = DateTime.UtcNow;
        var end = start.AddMilliseconds(158);
        int reads = 0;
        bool denied = await ChildConnectionFailure.CheckAsync(start, end, CancellationToken.None, (from, to, _) =>
        {
            Assert.AreEqual(start, from);
            Assert.AreEqual(end, to);
            return ChildConnectionFailure.Matches(++reads == 1 ? [] :
                [Start, new(First, 72, "PrepareForAccept"), Policy, Denied, new(First, 72, "Other")]);
        });
        Assert.IsTrue(denied);
        Assert.AreEqual(2, reads);
    }

    /// <summary>没有事件读取权限时不再重复查询，保留原始断开反馈。</summary>
    [TestMethod]
    public async Task InaccessibleChannelDoesNotInferDenial()
    {
        var start = DateTime.UtcNow;
        int reads = 0;
        bool denied = await ChildConnectionFailure.CheckAsync(start, start.AddMilliseconds(341), CancellationToken.None, (_, _, _) =>
        {
            reads++;
            throw new UnauthorizedAccessException();
        });
        Assert.IsFalse(denied);
        Assert.AreEqual(1, reads);
    }

    /// <summary>25H2 旧版本上同一活动先发送策略再被拒绝；不相关的普通远程桌面活动可以交错。</summary>
    [TestMethod]
    public void OnlyUnambiguousChildDenialMatches()
    {
        Assert.IsTrue(ChildConnectionFailure.Matches([Start, new(Other, 65, "RDP-Tcp#1"), Policy, Denied]));
        Assert.IsTrue(ChildConnectionFailure.Matches([new(First, 65, Listener), Policy, Denied]));
        Assert.IsFalse(ChildConnectionFailure.Matches([new(First, 65, "RDP-Tcp#1"), Policy, Denied]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, Denied, new(Other, 65, Listener)]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, Denied with { Activity = Other }]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Denied, Policy]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, new(First, 72, "AcceptConnection"), Denied]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, Denied, new(First, 66, Listener)]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, Denied with { Error = 0xC000015B }]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy, Denied with { Value = "RDP_TCP" }]));
        Assert.IsFalse(ChildConnectionFailure.Matches([Start, Policy]));
    }
}
