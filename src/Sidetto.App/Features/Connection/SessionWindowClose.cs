// 文件职责：按本次请求决定关闭连接窗口的行为。首页退出另走 PreviewClose，不继承这里的偏好。
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal enum SessionWindowAction { Ask = 0, Hide = 1, Disconnect = 2, SignOut = 3 }

internal readonly record struct SessionWindowChoice(SessionWindowAction Action, bool Remember = false);

/// <summary>相同的子会话编号也可能已经换了一次连接。只接受已确认属于原请求的操作。</summary>
internal readonly record struct SessionWindowTarget(long? Request, LoginAccount? Account, CloseTarget Session,
    bool CanDisconnect, bool CanHide)
{
    internal bool CanSignOut => Request.HasValue && Account != null && CanHide &&
        Session.Active && Session.CanSignOut;

    /// <summary>登录期间用最小化保留一个可见的返回入口，不能记成下次隐藏或注销。</summary>
    internal bool Allows(SessionWindowAction action) => action switch
    {
        SessionWindowAction.Hide => true,
        SessionWindowAction.Disconnect => CanDisconnect,
        SessionWindowAction.SignOut => CanSignOut,
        _ => false
    };
}

internal static class SessionWindowClose
{
    /// <summary>未就绪时不自动执行已记住的动作。关闭选择框、拒绝请求或中途换会话均不保存偏好。</summary>
    internal static void Run(SessionWindowAction saved, Func<SessionWindowTarget> read,
        Func<SessionWindowTarget, SessionWindowChoice> ask, Action<bool> hide, Func<bool> disconnect,
        Action<LoginAccount, SessionId> signOut, Action<SessionWindowAction> remember)
    {
        var before = read();
        var choice = before.CanHide && before.Allows(saved) ? new SessionWindowChoice(saved) : ask(before);
        if (!before.Allows(choice.Action)) return;
        if (read() != before) throw new InvalidOperationException(UiText.CloseStateChanged);
        switch (choice.Action)
        {
            case SessionWindowAction.Hide:
                hide(before.CanHide);
                break;
            case SessionWindowAction.Disconnect:
                if (!disconnect()) return;
                break;
            case SessionWindowAction.SignOut:
                signOut(before.Account!, before.Session.Child!.Value);
                break;
            default: return;
        }
        if (choice.Remember && before.CanHide) remember(choice.Action);
    }
}
