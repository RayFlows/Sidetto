// 文件职责：在宿主线程上按请求编号绑定主桌面、账户和子会话。状态不持有密码、窗口或 ActiveX。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal enum AccountIdentity { Unknown, Desktop, Independent }

/// <summary>主桌面代理和远控只能用于同一账户。独立账户不借用主桌面的代理和启动项。</summary>
internal readonly record struct AccountAccess(AccountIdentity Identity)
{
    internal bool Verified => Identity != AccountIdentity.Unknown;
    internal bool DesktopAgent => Identity == AccountIdentity.Desktop;
    internal bool Independent => Identity == AccountIdentity.Independent;
    internal bool Clipboard => Verified;
    internal bool RemoteRecovery(bool elevated, bool once) => DesktopAgent && elevated && !once;
    internal bool DesktopStartup(bool elevated) => DesktopAgent && elevated;
}

/// <summary>来自一次 Windows 归属核验。登录前允许尚无子会话，绑定后禁止替换。</summary>
internal readonly record struct SessionBinding(SessionId Parent, string Sid, SessionId? Child);

internal enum ConnectionPhase { Requested, Transport, SignedIn, Ready, Ended }

internal sealed record ConnectionSnapshot(long Id, SessionBinding Target, ConnectionPhase Phase,
    bool WatchRequested, bool Watching = false, bool? Locked = null, int? LogonError = null)
{
    internal bool Active => Phase != ConnectionPhase.Ended;
}

internal sealed class SessionConnection
{
    private long _serial;
    private long _submitted;
    private SessionBinding _requested;
    private long? _ending;
    internal ConnectionSnapshot? Current { get; private set; }
    internal event Action<ConnectionSnapshot>? Changed;
    internal bool Disconnecting => _ending.HasValue && Current?.Id == _ending;

    /// <summary>每次显式连接和重连都发新编号，哪怕 Windows 重用了同一个会话号。</summary>
    internal long Begin(SessionBinding target, bool watch)
    {
        if (target.Parent.Value == 0 || target.Child == target.Parent || target.Child?.Value == 0 ||
            string.IsNullOrWhiteSpace(target.Sid)) throw new InvalidOperationException(UiText.OwnerMismatch);
        long id = ++_serial;
        _requested = target;
        Publish(new(id, target, ConnectionPhase.Requested, watch));
        return id;
    }

    /// <summary>准备工作完成后重新比对原目标。新出现的子会话即使同属一个账户，也要回首页明确选择重新连接。</summary>
    internal void Submit(long id, SessionBinding observed, Action send)
    {
        if (Disconnecting || Current is not { Phase: ConnectionPhase.Requested } request ||
            request.Id != id || request.Target != observed || _requested != observed || _submitted == id)
            throw new InvalidOperationException(UiText.TargetChanged);
        // ActiveX 可在调用返回前同步派发回调，此时相同请求也不能再次提交。
        _submitted = id;
        send();
    }

    /// <summary>事件源在请求开始时保存编号。登录完成不代表子会话已通过归属核验。</summary>
    internal bool Receive(long id, RdpPreviewNotice notice)
    {
        if (Current is not { Active: true } state || state.Id != id) return false;
        switch (notice.Kind)
        {
            case RdpPreviewEvent.Connected when state.Phase == ConnectionPhase.Requested:
                Publish(state with { Phase = ConnectionPhase.Transport });
                break;
            case RdpPreviewEvent.LoginComplete when state.Phase < ConnectionPhase.SignedIn:
                Publish(state with { Phase = ConnectionPhase.SignedIn, LogonError = null });
                break;
            case RdpPreviewEvent.LogonNotice when notice.Code is not (-2 or -3 or -4):
                Publish(state with { LogonError = notice.Code });
                break;
            case RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError:
                Cancel(id);
                break;
        }
        return true;
    }

    /// <summary>以会话重新核验和输入阻断的实际结果更新状态。失配时立即撤销旧操作。</summary>
    internal void Observe(long id, SessionBinding target, bool ready, bool? locked, bool watching)
    {
        if (Current is not { Active: true } state || state.Id != id) return;
        if (state.Target.Parent != target.Parent || state.Target.Sid != target.Sid ||
            target.Child == target.Parent || target.Child?.Value == 0 ||
            (state.Target.Child != null && state.Target.Child != target.Child))
        {
            Cancel(id);
            return;
        }
        ready &= target.Child.HasValue && locked == false;
        var phase = ready ? ConnectionPhase.Ready :
            state.Phase == ConnectionPhase.Ready ? ConnectionPhase.SignedIn : state.Phase;
        Publish(state with { Target = target, Phase = phase, Locked = locked, Watching = ready && watching, LogonError = ready ? null : state.LogonError });
    }

    /// <summary>只把明确的模式切换记在本次连接中；锁屏和临时失焦不改动选择。</summary>
    internal void SetWatch(long id, bool enabled, bool confirmed = true)
    {
        if (Current is { Active: true } state && state.Id == id)
            Publish(state with { WatchRequested = enabled, Watching = confirmed && enabled && state.Phase == ConnectionPhase.Ready });
    }

    /// <summary>执行延迟操作之前，要求请求、最近核实的身份和刚读到的目标同时匹配。</summary>
    internal bool CanOperate(long id, SessionBinding target) =>
        !Disconnecting && Current is { Phase: ConnectionPhase.Ready, Locked: false } state &&
        state.Id == id && state.Target == target;

    /// <summary>原生调用可能拒绝断开，也可能同步派发断开事件。只在接受后撤销原请求，不碰重入时的新请求。</summary>
    internal bool Disconnect(Action disconnect)
    {
        if (_ending.HasValue) return false;
        long? id = Current?.Id;
        _ending = id;
        try
        {
            disconnect();
            if (id.HasValue) Cancel(id.Value);
            return Current?.Id == id;
        }
        finally { _ending = null; }
    }

    /// <summary>取消指定的一次请求。旧请求的取消不得影响新连接。</summary>
    internal void Cancel(long id)
    {
        if (Current is { Active: true } state && state.Id == id)
            Publish(state with { Phase = ConnectionPhase.Ended, Watching = false, WatchRequested = false });
    }

    /// <summary>轮询结果相同时不触发重复刷新。</summary>
    private void Publish(ConnectionSnapshot next)
    {
        if (next == Current) return;
        Current = next;
        Changed?.Invoke(next);
    }
}
