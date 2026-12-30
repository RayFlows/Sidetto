/*
 * 文件职责：在已核验的子会话里打开独立的助手进程，主窗口退出时一并收回托盘图标。
 * 通信范围：只接收本窗口启动的助手发来的固定选项。会话编号、权限和操作目标均由主窗口决定。
 */
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Processes;

namespace Sidetto.App;

internal sealed class AssistantLink(Action<string, LogLevel> log, IChildSessionProcessLauncher launcher,
    Func<SessionId, LoginAccount, CancellationToken, Task<Stream>>? connectIndependent = null)
{
    internal const string Argument = AssistantProtocol.Argument;
    internal const string ExecutableName = WindowsTaskSchedulerChildSessionProcessStarter.AssistantExecutable;
    private CancellationTokenSource? _stop;
    private Task _lifetime = Task.CompletedTask;
    private (SessionId Session, LoginAccount? Account)? _target;
    private bool _openRequested;
    private int _openRequest;
    private long? _retryAt;

    internal bool Ready { get; private set; }
    internal event Action<string>? Unavailable;

    /// <summary>等用户主动发起的连接完成核验后再展开。自动重连不会产生新的展开请求。</summary>
    internal void RequestOpen() => _openRequested = true;

    /// <summary>同一桌面复用助手。首次启动超时后，在下次核验通过时补试一次。</summary>
    internal void Attach(SessionId child, Func<AssistantStatus> status, Action<AssistantAction>? request, LoginAccount? independent = null)
    {
        bool open = _openRequested;
        _openRequested = false;
        if (open) _openRequest++;
        bool same = _target == (child, independent);
        bool retry = same && !open;
        if (same && !_lifetime.IsCompleted) return;
        if (retry && (_retryAt == null || Environment.TickCount64 < _retryAt)) return;
        var previous = StopAsync();
        _target = (child, independent);
        _stop = new();
        _lifetime = ServeAsync(previous, child, retry, status, request, independent, _stop);
    }

    /// <summary>关窗直接撤销，更新器可以额外等待助手释放正在使用的程序文件。</summary>
    internal Task StopAsync()
    {
        _stop?.Cancel();
        _stop = null;
        _target = null;
        _openRequested = false;
        _retryAt = null;
        Ready = false;
        return _lifetime;
    }

    /// <summary>核对 Windows 返回的进程和管道端点。所有界面状态和请求都在主窗线程上处理。</summary>
    private async Task ServeAsync(Task previousLifetime, SessionId child, bool retry, Func<AssistantStatus> status,
        Action<AssistantAction>? request, LoginAccount? independent, CancellationTokenSource stop)
    {
        var token = stop.Token;
        bool shown = false;
        try
        {
            // 快速关开时，等旧助手释放子会话内的单实例锁。
            await previousLifetime;
            token.ThrowIfCancellationRequested();
            log(string.Format(retry ? UiText.AssistantRestarting : UiText.AssistantStarting, child.Value), LogLevel.Info);
            bool separate = independent != null;
            string id = Guid.NewGuid().ToString("N");
            using var worker = separate ? null : await Task.Run(() => launcher.StartAsync(child,
                new ChildProcessStartRequest(Path.Combine(AppContext.BaseDirectory, ExecutableName),
                    [Argument, child.Value.ToString(), Environment.ProcessId.ToString(), id]), token), token);
            using Stream pipe = independent == null ? await OpenDesktopPipe(worker!, id, child, token) :
                await Task.Run(() => (connectIndependent ?? OpenIndependentPipe)(child, independent, token), token);
            try
            {
                token.ThrowIfCancellationRequested();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                AssistantStatus ReadState() => AssistantProtocol.ForChannel(status(), separate, _openRequest);
                using var writer = new StreamWriter(pipe, leaveOpen: true);
                AssistantStatus previous = ReadState();
                byte[] message = new byte[1];
                // 双向核验后才允许同一子会话的手动助手让位，收到显示回执或断开后立即撤销。
                using (separate ? null : AssistantHandoff.Offer(child.Value))
                {
                    await AssistantProtocol.WriteAsync(writer, previous, timeout.Token);
                    await pipe.ReadExactlyAsync(message, timeout.Token);
                    token.ThrowIfCancellationRequested();
                    if (separate && message[0] == AssistantProtocol.Reused)
                    {
                        log(string.Format(UiText.AssistantReused, child.Value), LogLevel.Info);
                        return;
                    }
                    if (message[0] != AssistantProtocol.Shown) throw new IOException(UiText.AssistantNotShown);
                }
                Ready = shown = true;
                log(string.Format(UiText.AssistantShown, child.Value), LogLevel.Info);
                Task<int>? next = null;
                while (!token.IsCancellationRequested)
                {
                    var current = ReadState();
                    if (previous != current)
                    {
                        await AssistantProtocol.WriteAsync(writer, current, token);
                        previous = current;
                    }
                    next ??= pipe.ReadAsync(message.AsMemory(), token).AsTask();
                    if (await Task.WhenAny(next, Task.Delay(1000, token)) != next) continue;
                    if (await next == 0) throw new EndOfStreamException(UiText.AssistantEnded);
                    next = null;
                    token.ThrowIfCancellationRequested();
                    if (message[0] == AssistantProtocol.Shown) log(string.Format(UiText.AssistantShown, child.Value), LogLevel.Info);
                    else if (separate) throw new IOException(UiText.AssistantIdentityError);
                    else if (Enum.IsDefined((AssistantAction)message[0])) request?.Invoke((AssistantAction)message[0]);
                }
            }
            finally
            {
                if (_stop == stop) Ready = false;
                pipe.Close();
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { if (worker != null) await worker.WaitForExitAsync(wait.Token); }
                catch (OperationCanceledException) { }
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            bool again = !shown && !retry && ex is OperationCanceledException or IOException
                or ChildProcessLaunchException { Stage: "AgentTimeout" };
            if (again) _retryAt = Environment.TickCount64 + 2000;
            string hint = shown ? UiText.AssistantInterrupted : UiText.AssistantTryAgain;
            string detail = ex is OperationCanceledException ? UiText.AssistantTimeout :
                ex.Message == UiText.AssistantIdentityError || ex.Message == UiText.AssistantNotShown ||
                ex.Message == UiText.AssistantEnded ? ex.Message : "";
            string message = again ? string.Format(UiText.AssistantUnavailable, detail, UiText.RetryOnce) :
                (detail.Length > 0 ? detail + " " : "") + hint;
            log(FailureDetail.Format(message, ex), again ? LogLevel.Warning : LogLevel.Error);
            if (!again && !token.IsCancellationRequested) Unavailable?.Invoke(shown ? UiText.AssistantLostNotice : UiText.AssistantStartNotice);
        }
        finally
        {
            if (_stop == stop) _stop = null;
            stop.Dispose();
        }
    }

    /// <summary>独立账户由主桌面持有管道，只允许本次验证通过的目标账户中的固定助手接入。</summary>
    private static Task<Stream> OpenIndependentPipe(SessionId child, LoginAccount account, CancellationToken token) =>
        WindowsTaskSchedulerChildSessionProcessStarter.ConnectAssistantAsync(child,
            IndependentSessionAgent.Target(child, account), token);

    /// <summary>同账户沿用助手侧创建管道的协议，按进程句柄和会话核验后交给共用的状态循环。</summary>
    private static async Task<Stream> OpenDesktopPipe(IManagedChildProcess worker, string id, SessionId child, CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", AssistantProtocol.Prefix + id, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await pipe.ConnectAsync(timeout.Token);
            var process = worker.GetSnapshot();
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int peer) || peer != process.ProcessId ||
                process.SessionId != child || process.State != ChildProcessState.Running)
                throw new IOException(UiText.AssistantIdentityError);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    /// <summary>管道服务端必须是本次由主程序拉起的助手。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int process);
}
