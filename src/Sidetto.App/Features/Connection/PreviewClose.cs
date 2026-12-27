/*
 * 文件职责：在普通关窗时确认注销意图，防止确认期间目标变化导致误注销。
 * 操作边界：由宿主提供现场状态、确认方式和注销动作；更新退出不经过此流程。
 */
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal enum ExitChoice { Cancel, Keep, SignOut }

/// <summary>子会话编号可以用来提示，但不能单独作为注销授权。</summary>
internal readonly record struct CloseTarget(bool Active, SessionId? Child, bool Verified = false)
{
    internal bool CanSignOut => Verified && Child is { Value: > 0 };
}

internal static class PreviewClose
{
    /// <summary>保留时只关闭应用。只有明确选择注销、而且弹窗前后目标和状态都一致才提交注销。</summary>
    internal static bool Confirm(Func<CloseTarget> read, Func<CloseTarget, ExitChoice> ask, Action<SessionId> logoff)
    {
        var before = read();
        if (!before.Active && before.Child == null) return true;
        switch (ask(before))
        {
            case ExitChoice.Keep: return true;
            case ExitChoice.SignOut when before.CanSignOut && before.Child is { } id:
                if (read() != before) throw new InvalidOperationException(UiText.CloseStateChanged);
                logoff(id);
                return true;
            default: return false;
        }
    }
}
