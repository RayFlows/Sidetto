/*
 * 文件职责：在交接安装前取消自动重连，等待本次预览真正断开。
 * 操作边界：取消或超时都必须阻止交接；没有注销子会话的入口。
 */
namespace Sidetto.App;

/// <summary>控制更新退出前的断开顺序，保留仍在运行的子会话。</summary>
internal static class UpdateDisconnect
{
    /// <summary>已有断开请求时只等 ActiveX 确认，保留子会话。</summary>
    internal static async Task WaitAsync(Func<bool> disconnectPending, Func<bool> connected,
        Action disconnect, CancellationToken lifetime)
    {
        lifetime.ThrowIfCancellationRequested();
        bool alreadyRequested = disconnectPending();
        if (!alreadyRequested && connected()) disconnect();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        while (connected())
            await Task.Delay(100, timeout.Token);
    }
}
