// 文件职责：在宿主线程协调一次连接从身份绑定、原生提交到断开的整个寿命。这里不持有窗口或密码。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>原生控件和离线事件源都通过这个边界工作。提交时借用凭据，返回后由调用方释放。</summary>
internal interface IConnectionTransport
{
    event Action<RdpPreviewNotice>? Notice;
    void Connect(SessionId? target, WindowsChildSessionCredentials? credentials, bool relativeMouse);
    SessionSnapshot Verify(SessionObservation? stable);
    void Disconnect();
}

internal sealed class RdpConnectionTransport(ChildSessionPreviewControl preview,
    Action<WindowsChildSessionCredentials?>? request = null) : IConnectionTransport
{
    public event Action<RdpPreviewNotice>? Notice
    {
        add => preview.ConnectionNotice += value;
        remove => preview.ConnectionNotice -= value;
    }

    /// <summary>只根据刚核实的原始绑定决定新建或重连，不依赖首页当前显示的文字。</summary>
    public void Connect(SessionId? target, WindowsChildSessionCredentials? credentials, bool relativeMouse)
    {
        preview.RelativeMouseForConnection = relativeMouse;
        if (request != null) request(credentials);
        else if (target is { } existing) preview.ReconnectPreview(existing, credentials);
        else preview.ConnectPreview(credentials);
    }

    /// <summary>首次绑定、登录、解锁和目标变动均交给控件实时核验，稳定显示时复用同轮的快照。</summary>
    public SessionSnapshot Verify(SessionObservation? stable) =>
        stable != null && preview.VerifiedConnectionTarget is { } bound && stable.Child?.Id == bound
            ? preview.VerifyObservedChild(stable.Parent, stable.Child) : preview.VerifyConnectedChildSession();

    /// <summary>取消尚在准备中的请求时控件可能没有连接。</summary>
    public void Disconnect()
    {
        if (preview.GetConnectionState() != RdpPreviewConnectionState.Disconnected) preview.DisconnectPreview();
    }
}

internal sealed class ConnectionCoordinator : IDisposable
{
    private readonly SessionAccounts _accounts;
    private readonly ISessionInspector _inspector;
    private readonly IConnectionTransport _transport;
    private readonly Action<SessionId> _signOut;
    private readonly Func<DateTime, DateTime, CancellationToken, EarlyFailure, Task<bool>>? _checkFailure;
    private readonly Func<UnlockAttempt, CancellationToken, Task<bool>>? _checkUnlock;
    private readonly Func<LoginAccount, SessionId?, IDisposable?>? _openBroker;
    private IDisposable? _broker;
    private CancellationTokenSource? _diagnostic;
    private UnlockAttempt? _unlock;
    private bool _lockedReconnect, _unlockDenied;
    private DateTime _startedUtc;
    private long? _readyRequest;
    internal ConnectionAttempt Attempt { get; private set; }
    private bool _disposed;
    internal SessionConnection State { get; } = new();
    internal LoginAccount? Owner { get; private set; }
    internal LatestRead<SessionObservation> Monitor { get; } = new();
    internal Action<RdpPreviewNotice> NoticeSink { get; private set; }
    internal bool Recovering { get; set; }
    internal event Action<RdpPreviewNotice, bool>? Notice;
    internal event Action<ConnectionProblem>? Failure;
    internal event Action<long>? UnlockDenied;
    internal event Action<string, LogLevel>? Log;

    /// <summary>只订阅事件，不创建原生句柄、查询账户或发起连接。</summary>
    internal ConnectionCoordinator(SessionAccounts accounts, ISessionInspector inspector, IConnectionTransport transport,
        Action<SessionId> signOut, Func<DateTime, DateTime, CancellationToken, EarlyFailure, Task<bool>>? checkFailure = null,
        Func<LoginAccount, SessionId?, IDisposable?>? openBroker = null,
        Func<UnlockAttempt, CancellationToken, Task<bool>>? checkUnlock = null)
    {
        _accounts = accounts;
        _inspector = inspector;
        _transport = transport;
        _signOut = signOut;
        _checkFailure = checkFailure;
        _checkUnlock = checkUnlock;
        _openBroker = openBroker;
        State.Changed += OnState;
        NoticeSink = notice => Receive(null, notice);
        _transport.Notice += NoticeSink;
    }

    /// <summary>登录通知不代表桌面就绪。同一次连接的解锁或观看切换不会重复写就绪日志。</summary>
    private void OnState(ConnectionSnapshot state)
    {
        if (_unlock?.Id == state.Id)
        {
            if (state.Phase is ConnectionPhase.Ended or ConnectionPhase.Ready) StopDiagnostics();
            else ObserveUnlock();
        }
        if (state.Phase != ConnectionPhase.Ready || _readyRequest == state.Id || state.Target.Child is not { } child) return;
        _readyRequest = state.Id;
        Log?.Invoke($"{Attempt} · {string.Format(UiText.ChildDesktopReady, child.Value)}", LogLevel.Info);
    }

    /// <summary>操作前重新读取归属，使在途的异步快照失效。</summary>
    internal void Recheck()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Monitor.Invalidate();
        _lockedReconnect = false;
        var parent = _inspector.GetCurrentSession();
        var child = _inspector.TryGetChildSession();
        _accounts.Refresh(parent, child);
        _lockedReconnect = IsLockedReconnect(child);
    }

    /// <summary>固定每轮消息的请求号。只为当前独立账户保留助手和启动项判定通道。</summary>
    internal long Begin(bool watch)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Retire();
        long id = State.Begin(_accounts.Binding, watch);
        Attempt = new(id, _accounts.Access.Independent, _accounts.Administrator, _accounts.Existing.HasValue);
        Owner = _accounts.Selected;
        _startedUtc = default;
        _transport.Notice -= NoticeSink;
        NoticeSink = notice => Receive(id, notice);
        _transport.Notice += NoticeSink;
        if (_accounts.Access.Independent) _broker = _openBroker?.Invoke(_accounts.Selected, _accounts.Existing);
        return id;
    }

    /// <summary>比对整个请求和当前系统归属。新建请求没有编号时，也必须与本轮系统查到的子会话相同。</summary>
    internal void RequireChild(SessionId child)
    {
        if (State.Current is not { Active: true } request || Owner == null)
            throw new InvalidOperationException(UiText.OwnerMismatch);
        _accounts.Require(Owner, child);
        if ((request.Target with { Child = request.Target.Child ?? child }) != _accounts.Binding)
            throw new InvalidOperationException(UiText.TargetChanged);
    }

    /// <summary>原生核验可能重入消息循环；新请求不能采用旧请求的结果。未就绪只返回说明，不授予操作权。</summary>
    internal (SessionId? Target, string? Message) VerifyDesktop(SessionObservation? stable)
    {
        long? id = State.Current?.Id;
        try
        {
            var child = _transport.Verify(stable);
            if (id != State.Current?.Id || !child.IsChildSession || !child.IsDesktopReady || child.StateQueryError != null)
                throw new InvalidOperationException(UiText.TargetChanged);
            RequireChild(child.Id);
            return (child.Id, null);
        }
        catch (InvalidOperationException ex) { return (null, ex.Message); }
    }

    /// <summary>归属不明时降级，已确认换人或换会话时回收本次请求的通道和诊断。</summary>
    internal void Observe(long? id, SessionSnapshot? child, bool ready, bool watching)
    {
        if (State.Current is not { Active: true } request || id != request.Id) return;
        _lockedReconnect = IsLockedReconnect(child);
        if (!_accounts.Access.Verified)
        {
            State.Observe(request.Id, request.Target, false, null, false);
            return;
        }
        State.Observe(request.Id, _accounts.Binding, ready, child?.IsLocked, watching);
        if (State.Current is { Active: false } ended && ended.Id == request.Id) Retire();
        // 已断开和已重连的快照都可能为锁定，第二次观察未必触发 Changed。
        else if (_unlock?.Id == request.Id) ObserveUnlock();
    }

    /// <summary>原生提交前再次比对主桌面、账户和子会话。凭据不存入请求或回调。</summary>
    internal void Submit(long id, WindowsChildSessionCredentials? credentials, bool relativeMouse)
    {
        Recheck();
        var binding = _accounts.Binding;
        State.Submit(id, binding, () =>
        {
            _startedUtc = DateTime.UtcNow;
            if (binding.Child != null && _accounts.Access.Independent && _accounts.Administrator == false &&
                _accounts.Selected == Owner && UnlockDenied != null)
                _unlock = new(id, binding, _accounts.Selected, _startedUtc);
            _transport.Connect(binding.Child, credentials, relativeMouse);
        });
    }

    /// <summary>原生拒绝断开时保留原请求；重入产生的新请求也不能被撤销。</summary>
    internal bool Disconnect()
    {
        Monitor.Invalidate();
        if (!State.Disconnect(_transport.Disconnect)) return false;
        Retire();
        return true;
    }

    /// <summary>从首页和退出框发起注销都必须再次核对用户指定的目标。</summary>
    internal void SignOut(LoginAccount account, SessionId session)
    {
        Recheck();
        _accounts.Require(account, session);
        _signOut(session);
        Retire();
    }

    /// <summary>只撤回本轮请求，不操作 Windows 会话。</summary>
    internal void Retire()
    {
        Monitor.Invalidate();
        if (State.Current is { } current) State.Cancel(current.Id);
        StopDiagnostics();
        _broker?.Dispose();
        _broker = null;
    }

    /// <summary>首次登录诊断和重连诊断互斥。结束请求或进入桌面时停止回查，之后手动锁屏不再诊断。</summary>
    private void StopDiagnostics()
    {
        _unlock = null;
        _lockedReconnect = _unlockDenied = false;
        _diagnostic?.Cancel();
        _diagnostic?.Dispose();
        _diagnostic = null;
    }

    /// <summary>已断开的会话同样可能为锁定，不能据此认定 Windows 已经尝试解锁。</summary>
    private bool IsLockedReconnect(SessionSnapshot? child) =>
        _unlock != null && _accounts.Access.Verified && child is
        {
            IsChildSession: true, StateQueryError: null, IsLocked: true,
            ConnectionState: SessionConnectionState.Active or SessionConnectionState.Connected
        } && child.Id == _unlock.Target.Child;

    /// <summary>锁屏只是查询的前提。失去归属、状态不明、换人或出现明确的其他登录错误时均不显示授权提示。</summary>
    private bool CanCheckUnlock(long id) =>
        !_disposed && !Recovering && !State.Disconnecting && _lockedReconnect &&
        _unlock is { } attempt && attempt.Id == id && _accounts.Access.Independent &&
        _accounts.Administrator == false && _accounts.Selected == attempt.Owner && _accounts.Binding == attempt.Target &&
        State.Current is { Phase: ConnectionPhase.Transport or ConnectionPhase.SignedIn, Locked: true } state &&
        state.Id == id && state.Target == attempt.Target &&
        (state.LogonError is null or -1 or -6 or 2 or 3 || UnlockFailure.Denied(state.LogonError));

    /// <summary>窗口延迟处理和用户答复时复核，旧提示不能跨请求或跨账户生效。</summary>
    internal bool IsUnlockDenied(long id) => _unlockDenied && CanCheckUnlock(id);

    /// <summary>每次重连至多开始一次短时查询。直接收到登录权拒绝时无需等待系统事件落盘。</summary>
    private void ObserveUnlock()
    {
        if (_unlockDenied || UnlockDenied == null || _unlock is not { } attempt || !CanCheckUnlock(attempt.Id)) return;
        if (UnlockFailure.Denied(State.Current?.LogonError)) ReportUnlockDenied(attempt.Id);
        else if (_diagnostic == null && _checkUnlock != null)
        {
            _diagnostic = new();
            _ = CheckUnlockAsync(attempt, _diagnostic.Token);
        }
    }

    /// <summary>后台只读事件，在原宿主线程复核请求并通知界面。</summary>
    private async Task CheckUnlockAsync(UnlockAttempt attempt, CancellationToken cancellation)
    {
        try
        {
            if (await _checkUnlock!(attempt, cancellation) && !cancellation.IsCancellationRequested)
                ReportUnlockDenied(attempt.Id);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    /// <summary>原生通知和系统事件即使同时确认，也只提示一次。</summary>
    private void ReportUnlockDenied(long id)
    {
        if (_unlockDenied || !CanCheckUnlock(id) || UnlockDenied == null) return;
        _unlockDenied = true;
        _diagnostic?.Cancel();
        Log?.Invoke($"{Attempt} · {UiText.HomeLogonDenied} (0xC000015B)", LogLevel.Error);
        UnlockDenied.Invoke(id);
    }

    /// <summary>传输、Windows 登录和桌面可用分别处理；迟到的通知不进入当前窗口或日志。</summary>
    private void Receive(long? id, RdpPreviewNotice notice)
    {
        if (_disposed || State.Current?.Id != id) return;
        Monitor.Invalidate();
        bool failed = false;
        if (State.Current is { Active: true } request && State.Receive(request.Id, notice) &&
            notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError && State.Current?.Id == id)
        {
            _broker?.Dispose();
            _broker = null;
            bool wasReady = _readyRequest == id;
            if (Failure != null && !State.Disconnecting && !Recovering &&
                (!wasReady || notice.Kind == RdpPreviewEvent.FatalError || RdpErrorDescription.IsDisconnectError(notice.Code)))
            {
                failed = true;
                ReportFailure(request, notice, wasReady);
            }
        }
        if (!_disposed && State.Current?.Id == id) Notice?.Invoke(notice, failed);
    }

    /// <summary>先反馈登录提示或断开，再按本次时间窗异步核对证据。原因码本身不足以诊断。</summary>
    private void ReportFailure(ConnectionSnapshot request, RdpPreviewNotice notice, bool wasReady)
    {
        var (home, detail) = RdpActivityLog.Failure(request, notice, wasReady, Attempt);
        Log?.Invoke($"{Attempt} · {detail}", LogLevel.Error);
        Failure?.Invoke(home);
        if (wasReady || _disposed || State.Current?.Id != request.Id || _checkFailure == null || request.Target.Child != null ||
            notice.Kind != RdpPreviewEvent.Disconnected || _startedUtc == default) return;
        if (request.LogonError is int code && RdpActivityLog.Describe(new(RdpPreviewEvent.LogonNotice, code)).Level == LogLevel.Warning)
            return;
        EarlyFailure? suspect = notice switch
        {
            { Code: 3, ExtendedCode: 0 } when request.Phase == ConnectionPhase.Requested => EarlyFailure.Initialization,
            { Code: 4, ExtendedCode: 0 or 7 } when _accounts.Access.Independent => EarlyFailure.AccessDenied,
            _ => null
        };
        if (suspect.HasValue)
        {
            _diagnostic = new();
            _ = CheckFailureAsync(request, suspect.Value, _diagnostic.Token);
        }
    }

    /// <summary>回查结果只对原始请求有效，取消或切换身份后不能改写反馈。</summary>
    private async Task CheckFailureAsync(ConnectionSnapshot request, EarlyFailure suspect, CancellationToken cancellation)
    {
        try
        {
            if (!await _checkFailure!(_startedUtc, DateTime.UtcNow, cancellation, suspect) ||
                cancellation.IsCancellationRequested || _disposed || State.Current?.Id != request.Id ||
                !_accounts.Access.Verified || _accounts.Binding != request.Target) return;
            if (suspect == EarlyFailure.Initialization)
            {
                Failure?.Invoke(new(UiText.HomeInitializationFailed, UiText.FaqInitialization));
                Log?.Invoke($"{Attempt} · {UiText.ChildInitializationFailed} {UiText.HomeInitializationFailed}", LogLevel.Error);
            }
            else if (_accounts.Access.Independent)
            {
                Failure?.Invoke(new(UiText.HomeDenied, UiText.FaqDenied));
                Log?.Invoke($"{Attempt} · {UiText.HomeDenied} (RDP_SEC · 0x80070005)", LogLevel.Error);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    /// <summary>先解除订阅再释放代理，避免原生窗口销毁时的最后一条通知进入首页。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Notice -= NoticeSink;
        State.Changed -= OnState;
        Retire();
    }
}
