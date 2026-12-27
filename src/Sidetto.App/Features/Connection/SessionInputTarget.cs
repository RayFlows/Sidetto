// 文件职责：从同一轮连接的核验结果派生快捷键与游戏鼠标目标。切换账户或重新连接时不沿用旧通道。
using Sidetto.Core.Sessions;
using Sidetto.Windows.Processes;

namespace Sidetto.App;

/// <summary>代理属于一次具体连接。同一编号被 Windows 复用时，不能继承前一次握手或输入。</summary>
internal readonly record struct SessionInputTarget(SessionId Session, long Request, LoginAccount? Independent)
{
    /// <summary>只从已登录、可操作的连接派生输入目标。观看时可保留快捷键注册，但不能接受它的回调或启用鼠标。</summary>
    internal static SessionInputTarget? Resolve(SessionConnection connection, SessionAccounts accounts,
        LoginAccount? owner, SessionId? verified, bool independentInstalled, bool subscriptionOnly = false)
    {
        if (verified is not { } id || accounts.Existing != id || !accounts.Access.Verified || owner != accounts.Selected ||
            connection.Current is not { } request || !subscriptionOnly && (request.Watching || request.WatchRequested) ||
            !connection.CanOperate(request.Id, accounts.Binding) || accounts.Separate && !independentInstalled) return null;
        return new(id, request.Id, accounts.Separate ? owner : null);
    }

    /// <summary>独立通道携带本次连接专属的身份复核，不使用同账户代理的默认路径。</summary>
    internal IndependentSessionTarget? Agent() =>
        Independent is { } account ? IndependentSessionAgent.Target(Session, account) : null;
}
