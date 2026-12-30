// 文件职责：两个预览窗口共用登录后的分辨率核对。仅在远端报告的尺寸有变化时记录，不调整用户设置。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class DesktopResolutionCheck(Func<SessionId, RemoteDesktopDisplay?> current,
    Action<string, LogLevel> log, Action<string>? warn = null)
{
    private RemoteDesktopDisplay? _lastDisplay;
    private Size? _lastSize;

    /// <summary>由桌面就绪后的刷新驱动。原生读取可能重入，读完再次确认仍是同一次连接。</summary>
    internal void Observe(SessionId child)
    {
        if (current(child) is not { } display || !display.TryRead(out var actual) ||
            (_lastDisplay == display && _lastSize == actual) || current(child) != display) return;
        _lastDisplay = display;
        _lastSize = actual;
        var requested = display.Requested;
        if (actual is not { } size)
            log(string.Format(UiText.ChildResolutionUnknown, requested), LogLevel.Info);
        else if (size == requested.ToSize())
            log(string.Format(UiText.ChildResolutionVerified, requested), LogLevel.Info);
        else
        {
            log(string.Format(UiText.DesktopSize, size.Width, size.Height, requested.Width, requested.Height), LogLevel.Warning);
            warn?.Invoke(string.Format(UiText.ChildResolutionMismatch, requested.Width, requested.Height, size.Width, size.Height));
        }
    }
}
