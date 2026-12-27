/*
 * 文件职责：统一活动记录的时间戳、级别和文件写入，协调历史分卷维护及打开日志目录。
 * 失败处理：文件不可写时界面仍接收原消息；同一轮持续故障只提示一次，恢复后可再次告警。
 * 生命周期：由宿主在界面线程创建与释放，显示方式由调用方决定。
 */
using System.ComponentModel;
using System.Diagnostics;

namespace Sidetto.App;

/// <summary>活动日志统一使用的严重程度，与窗口主题无关。</summary>
internal enum LogLevel { Info, Warning, Error }

/// <summary>管理一个预览实例的活动日志，文件与显示回调使用同一条记录。</summary>
internal sealed class ActivityLog : IDisposable
{
    private readonly string _directory;
    private readonly ActivityLogWriter _writer;
    private readonly Action<string> _openFolder;
    private readonly Action<string, LogLevel> _display;
    private readonly System.Windows.Forms.Timer _maintenance = new() { Interval = 60 * 60 * 1000 };
    private readonly Action<Action> _post;
    private volatile bool _closed;

    /// <summary>测试可指定隔离目录和打开方式，避免启动资源管理器。</summary>
    internal ActivityLog(string? directory, Action<string>? openFolder, Action<string, LogLevel> display,
        IActivityLogStore? store = null, Action<Action>? post = null)
    {
        _directory = directory ?? Path.Combine(UserDataMigration.Root, "Logs");
        _openFolder = openFolder ?? OpenFolderInExplorer;
        _display = display;
        _post = post ?? CaptureUi();
        _writer = new(store ?? new ActivityLogStore(_directory), (time, detail) =>
            Post(() => _display(string.Format(UiText.LogWriteError, time, detail), LogLevel.Warning)));
        _maintenance.Tick += (_, _) => _writer.Maintain(DateTime.UtcNow);
        _maintenance.Start();
    }

    /// <summary>捕获窗体线程的消息队列，不创建首页的窗口句柄。</summary>
    private static Action<Action> CaptureUi()
    {
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        return action => ui.Post(_ => action(), null);
    }

    /// <summary>文件错误只投递不等待；退出后丢弃已过期的界面回调，不能再写入被释放的控件。</summary>
    private void Post(Action show)
    {
        if (_closed) return;
        try { _post(() => { if (!_closed) show(); }); }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidAsynchronousStateException) { }
    }

    /// <summary>立即显示原消息，按同一时间戳排队写盘。故障提示只在界面显示，不递归写文件。</summary>
    internal void Append(string message, LogLevel level)
    {
        if (_closed) return;
        DateTime now = DateTime.Now;
        string line = $"[{now:HH:mm:ss}] {level.ToString().ToUpperInvariant()}  {message}";
        _writer.Append(line, now);
        _display(line, level);
    }

    /// <summary>用户点开目录时，先等这次点击之前的消息落盘，不阻塞界面或后续日志。</summary>
    internal void OpenDirectory() => _ = OpenDirectoryAsync();

    /// <summary>文件夹操作独立于写入队列，资源管理器响应慢时仍可继续记录连接状态。</summary>
    internal async Task OpenDirectoryAsync()
    {
        if (_closed) return;
        try
        {
            await _writer.FlushAsync().ConfigureAwait(false);
            await Task.Run(() =>
            {
                if (_closed) return;
                StartupUserAccess.AsUser(() => Directory.CreateDirectory(_directory));
                if (!_closed) _openFolder(_directory);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ActivityLogWriter.IsUnavailable(ex))
        {
            Post(() => Append(string.Format(UiText.LogOpenError, ex.Message), LogLevel.Error));
        }
    }

    /// <summary>按 Windows 的文件夹打开方式启动资源管理器。</summary>
    private static void OpenFolderInExplorer(string directory)
    {
        using var explorer = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true, Verb = "open" });
    }

    /// <summary>调用者可以在不退出的情况下等候已提交记录，例如核对写入内容。</summary>
    internal Task FlushAsync() => _writer.FlushAsync();

    /// <summary>窗口退出时停止接收新记录。宿主在消息循环结束后等待后台队列及日志句柄释放。</summary>
    internal Task CompleteAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _maintenance.Dispose();
        }
        return _writer.CompleteAsync();
    }

    /// <summary>销毁窗体不等待文件系统。</summary>
    public void Dispose() => _ = CompleteAsync();
}
