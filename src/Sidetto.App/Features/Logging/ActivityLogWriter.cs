// 文件职责：按界面提交的顺序在后台完成活动日志的追加、维护和关闭。后台不访问窗体或等待界面回调。
namespace Sidetto.App;

internal sealed class ActivityLogWriter(IActivityLogStore store, Action<DateTime, string> report)
{
    private Task _pending = Task.CompletedTask;
    private bool _closed, _writeFailed;

    /// <summary>仅界面线程提交。调用者只排队，即使上一项已经完成也不会在本线程操作文件。</summary>
    private void Enqueue(Action work)
    {
        if (!_closed) _pending = RunAfterAsync(_pending, work);
    }

    /// <summary>等待前一项退出，分卷、保留策略和同一故障只提示一次的状态始终由一个操作独占。</summary>
    private static async Task RunAfterAsync(Task previous, Action work)
    {
        await previous.ConfigureAwait(false);
        await Task.Run(work).ConfigureAwait(false);
    }

    /// <summary>失败不阻止后续消息写入，只有一次成功的追加才能结束当前告警。</summary>
    internal void Append(string line, DateTime localTime) => Enqueue(() =>
    {
        try
        {
            store.Append(line, localTime.ToUniversalTime());
            _writeFailed = false;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            if (!_writeFailed) report(localTime, ex.Message);
            _writeFailed = true;
        }
    });

    /// <summary>维护与写入使用同一队列，不会在追加或轮换期间释放句柄。</summary>
    internal void Maintain(DateTime utcNow) => Enqueue(() =>
    {
        try { store.Maintain(utcNow); }
        catch (Exception ex) when (IsUnavailable(ex)) { /* 维护可在下一个时点重试。 */ }
    });

    /// <summary>目录不可用、路径无效或权限临时失败均不能中止后续队列。</summary>
    internal static bool IsUnavailable(Exception error) =>
        ActivityLogStore.IsFileError(error) || error is ArgumentException or InvalidOperationException or NotSupportedException;

    /// <summary>等待调用时已经排队的操作，之后到达的事件不影响本次等待。</summary>
    internal Task FlushAsync() => _pending;

    /// <summary>关闭入口，最后一条记录落盘后再释放读租约。多次关闭返回同一个完成信号。</summary>
    internal Task CompleteAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _pending = ReleaseAsync(_pending);
        }
        return _pending;
    }

    /// <summary>即使队列发生意外异常，也在后台释放存储，不在窗口销毁事件里阻塞。</summary>
    private async Task ReleaseAsync(Task pending)
    {
        try { await pending.ConfigureAwait(false); }
        finally
        {
            try { await Task.Run(store.Dispose).ConfigureAwait(false); }
            catch (Exception ex) when (IsUnavailable(ex)) { /* 文件故障不会妨碍退出。 */ }
        }
    }
}
