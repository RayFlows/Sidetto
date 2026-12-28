// 文件职责：保存一次 RDP 连接的请求尺寸和控件报告的远端像素尺寸，重新连接时重新采样。
using System.Drawing;
using System.Runtime.InteropServices;

namespace Sidetto.Windows.RemoteDesktop;

internal sealed class RemoteDesktopDisplay(RemoteDesktopResolution requested, Func<Size?> readBounds)
{
    private Size? _reported;
    private int _attempts;

    internal RemoteDesktopResolution Requested { get; } = requested;

    /// <summary>接收 OnRemoteDesktopSizeChange。等桌面核验后再展示。</summary>
    internal void OnSizeChange(int width, int height)
    {
        if (width > 0 && height > 0) _reported = new Size(width, height);
    }

    /// <summary>登录页的尺寸不代表用户桌面。即使之后读取失败，也不能用登录页的通知补齐。</summary>
    internal void OnLoginComplete() => _reported = null;

    /// <summary>首次就绪时查询桌面边界。没有任何尺寸时借用后两次刷新补查，之后只接收变化通知。</summary>
    internal bool TryRead(out Size? actual)
    {
        const int maxAttempts = 3;
        if (_attempts == 0 || (_reported == null && _attempts < maxAttempts))
        {
            _attempts++;
            // 仅在没有更新的测量结果时使用登录后收到的远端通知。
            Size? previous = _reported;
            _reported = null;
            try
            {
                Size? bounds = readBounds();
                // COM 调用期间可能已有精确的远端像素通知到达。
                if (bounds is { Width: > 0, Height: > 0 }) _reported ??= bounds;
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidOperationException
                or InvalidCastException or ArgumentException)
            {
                // 只读诊断失败不能改变连接状态，也不能拿配置值冒充远端回报。
            }
            _reported ??= previous;
        }
        actual = _reported;
        return actual.HasValue || _attempts >= maxAttempts;
    }
}
