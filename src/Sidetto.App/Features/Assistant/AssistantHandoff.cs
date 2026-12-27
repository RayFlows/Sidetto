// 文件职责：等待上一轮助手释放窗口；同账户可以交接完整助手，独立账户只唤回原窗口。
using System.Security.Principal;
using Sidetto.SessionIdentity;

namespace Sidetto.App;

internal static class AssistantHandoff
{
    /// <summary>仅在主程序确认完整助手进程、等待首次显示的这段时间内允许交接。不同会话或账户不共享授权。</summary>
    internal static ChildSessionBroker Offer(uint child)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new(Channel(identity.User!.Value, child), () =>
            ChildSessionBroker.QueryChild() == child ? child : null);
    }

    /// <summary>简版助手只在主桌面仍确认自己是本次目标时退出。单独发一个同名事件不能关闭窗口。</summary>
    internal static bool IsOffered(string sid, uint child) =>
        ChildSessionProof.Ask(Channel(sid, child), owner => owner == sid);

    /// <summary>与普通子会话查询分开命名，长期开着的首页不代表正在接管助手。</summary>
    private static string Channel(string sid, uint child) => $"Sidetto.Assistant.Handoff.{sid}.{child}";

    /// <summary>只有手动打开的同账户助手接收交接通知。普通唤回、独立账户和已连接的助手没有退出入口。</summary>
    internal static IDisposable? Listen(string show, AssistantMode mode, Func<bool> offered, Action<Action> post, Action release)
    {
        if (mode != AssistantMode.SameAccount) return null;
        var receiver = DesktopInstance.TryAcquireQuietly(show + ".Handoff");
        // 消息队列可能比新助手的等待时间长。先等原窗口能响应，再异步复核主桌面是否仍在等交接。
        receiver?.Listen(() => post(async () =>
        {
            if (await Task.Run(offered).ConfigureAwait(false)) post(release);
        }));
        return receiver;
    }

    /// <summary>快速重开时等上一个助手退出。独立账户不发让位信号，仍在运行的手动窗口只唤回一次。</summary>
    internal static DesktopInstance? Acquire(string show, CancellationToken stop, bool independent = false)
    {
        bool notified = false;
        long deadline = Environment.TickCount64 + (independent ? 500 : 2000);
        do
        {
            stop.ThrowIfCancellationRequested();
            var single = DesktopInstance.TryAcquireQuietly(show);
            if (single != null) return single;
            // 简版可能刚取得单实例，还没开始监听。重试时不触发普通的托盘唤回。
            if (!independent && !notified && EventWaitHandle.TryOpenExisting(show + ".Handoff", out var signal))
            {
                using (signal) notified = signal.Set();
            }
            if (stop.WaitHandle.WaitOne(25)) stop.ThrowIfCancellationRequested();
        } while (Environment.TickCount64 < deadline);
        stop.ThrowIfCancellationRequested();
        return independent ? DesktopInstance.TryAcquire(show) : null;
    }
}
