// 文件职责：按启动代理目录、主桌面会话和独立账户 SID 选择判定通道。普通权限助手通道不参与登录拦截。
using System.Security.Principal;
using Sidetto.Core.Sessions;
using Sidetto.SessionIdentity;
using Sidetto.StartupGate;

namespace Sidetto.App;

internal sealed class StartupSessionBroker : IDisposable
{
    private readonly ChildSessionBroker _broker;

    /// <summary>主桌面在窗口创建前开始监听，覆盖刚建立子会话而预览尚未就绪的时段。</summary>
    internal StartupSessionBroker(string? gateDirectory = null, Func<uint?>? currentChild = null)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string name = Dispatcher.PipeName(gateDirectory ?? StartupRegistrations.DefaultGateDirectory) + "." + process.SessionId;
        _broker = new(name, currentChild ?? ChildSessionBroker.QueryChild);
    }

    private StartupSessionBroker(ChildSessionBroker broker) => _broker = broker;

    /// <summary>仅在本窗口发起的独立账户连接期间监听。每次请求都用新的系统快照复核归属。</summary>
    internal static StartupSessionBroker ForIndependent(LoginAccount account, SessionId? expected, bool assistantOnly = false)
    {
        var proof = ChildSessionOwner.ForWindows(account, expected);
        return new(new ChildSessionBroker(ChildSessionProof.Channel(account.Sid, assistantOnly), proof.Check,
            new SecurityIdentifier(account.Sid)));
    }

    /// <summary>连接结束后立即停止对该账户的判定。</summary>
    public void Dispose() => _broker.Dispose();
}
