// 文件职责：把窗口的请求与已核实的 Windows 会话绑定。原生调用仍由原来的 UI 线程发起。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly ConnectionCoordinator _coordinator;
    private readonly SessionConnection _connection;
    private bool _pendingWatchRecovery;

    /// <summary>仅正式客户端创建跨账户通道。初始化失败不授予未确认的权限。</summary>
    private IDisposable? OpenChildBroker(LoginAccount account, SessionId? child)
    {
        if (!_watchSessionChanges || typeof(Program).Assembly != System.Reflection.Assembly.GetEntryAssembly()) return null;
        try { return StartupSessionBroker.ForIndependent(account, child, assistantOnly: _administrator != true); }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            AppendLog(UiText.IndependentStartupUnavailable, LogLevel.Warning);
            return null;
        }
    }

    /// <summary>手动和自动连接共用本次观看意图与同一个请求协调器。</summary>
    private long BindRequest(bool watch)
    {
        _pendingWatchRecovery = false;
        return _coordinator.Begin(watch);
    }

    /// <summary>先设置画面和共享，再由协调器核对身份并向原生控件提交。</summary>
    private void SubmitRequest(long id, WindowsChildSessionCredentials? credentials)
    {
        _sharing.Prepare();
        _coordinator.Submit(id, credentials, NativeMouseRequested);
    }

    /// <summary>取消本次界面意图，不向 Windows 发送注销命令。</summary>
    private void RetireRequest()
    {
        _pendingWatchRecovery = false;
        _coordinator.Retire();
    }

    /// <summary>只把已核实属于当前请求的失败反馈到首页。</summary>
    private void PresentFailure(ConnectionProblem message)
    {
        if (IsDisposed || Disposing) return;
        _homeFailure = message;
        RefreshHome();
    }
}
