/*
 * 文件职责：同一账户在当前 Windows 会话中重复打开同一份 Sidetto 时，唤回已有主窗口。
 * 唤回请求只有一个信号，不传递窗口句柄、命令行或文件路径。
 */
using System.Security.Cryptography;
using System.Text;

namespace Sidetto.App;

internal sealed class DesktopInstance : IDisposable
{
    private readonly EventWaitHandle _activation;
    private RegisteredWaitHandle? _listener;

    /// <summary>主窗口在整个运行期间持有本次启动创建的唤回事件。</summary>
    private DesktopInstance(EventWaitHandle activation) => _activation = activation;

    /// <summary>Local 限制在当前 Windows 会话，开发版和安装版可以分别运行。</summary>
    internal static string Name(string sid, string directory)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
        return $@"Local\Sidetto.Desktop.{sid}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))}";
    }

    /// <summary>第一次授权还没结束时合并重复点击。已经有窗口时直接唤回，省去再次授权。</summary>
    internal static int RequestOnce(string name, Func<int> request)
    {
        using var pending = new Mutex(false, name + ".Starting", out bool first);
        if (!first) return 0;
        if (!EventWaitHandle.TryOpenExisting(name, out var existing)) return request();
        using (existing) existing.Set();
        return 0;
    }

    /// <summary>由最终显示窗口的进程创建。用同一账户的普通权限登记，桌面快捷方式也能发出唤回信号。</summary>
    internal static DesktopInstance? TryAcquire(string name) => Acquire(name, activate: true);

    /// <summary>卸载只检查是否运行，不唤回已有窗口。</summary>
    internal static DesktopInstance? TryAcquireQuietly(string name) => Acquire(name, activate: false);

    /// <summary>在同一事件的创建操作中判断当前进程是否可以接管。</summary>
    private static DesktopInstance? Acquire(string name, bool activate) => StartupUserAccess.AsUser(() =>
    {
        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool first);
        if (first) return new DesktopInstance(activation);
        using (activation) { if (activate) activation.Set(); }
        return null;
    });

    /// <summary>等主窗口显示再处理唤回，启动期间收到的多次点击只需还原一次。</summary>
    internal void Listen(Action restore) =>
        _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => restore(), null, Timeout.Infinite, false);

    /// <summary>关窗后停止接收唤回请求，释放本次启动的事件句柄。</summary>
    public void Dispose()
    {
        _listener?.Unregister(null);
        _activation.Dispose();
    }
}
