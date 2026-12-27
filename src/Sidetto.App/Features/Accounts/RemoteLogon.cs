// 文件职责：区分已由 Windows 配置的远程桌面组成员和用户在 Sidetto 中主动添加的成员。
using Sidetto.Core.Sessions;

namespace Sidetto.App;

/// <summary>仅表示本地远程桌面用户组的成员关系，不保证系统策略允许登录。</summary>
internal enum RemoteLogonState { Off, Managed, External }

internal interface IRemoteLogon
{
    /// <summary>查询所选标准账户的组成员身份；外部授权只供显示。</summary>
    RemoteLogonState ReadRemoteLogon(LoginAccount account);

    /// <summary>只在用户确认后调用。已有子会话时必须仍是同一编号、同一账户。</summary>
    RemoteLogonState SetRemoteLogon(LoginAccount account, SessionId? expectedChild, bool enabled);
}

internal sealed class RemoteLogonGrant(Action verify, Func<bool, bool> inGroup, Func<bool> marked,
    Action<bool> mark, Func<bool, bool> update)
{
    /// <summary>复用连接时的身份判定。允许自己的锁屏或断开会话；没有子会话时须已保存该账户的选择。</summary>
    internal static void RequireStandard(ILocalAccounts local, ISessionInspector inspector, LoginAccount account,
        SessionId? expectedChild, bool changing)
    {
        var parent = inspector.GetCurrentSession();
        if (!parent.IsDesktopReady || parent.StateQueryError != null)
            throw new InvalidOperationException(UiText.OwnerMismatch);
        var child = inspector.TryGetChildSession();
        var state = new SessionAccounts(local);
        state.Refresh(parent, child);
        state.Require(account, changing ? expectedChild : child?.Id);
        if (!state.Separate || state.Administrator != false)
            throw new InvalidOperationException(UiText.LocalChanged);
    }

    /// <summary>观察到直接成员身份已消失时作废旧登记，避免以后认领管理员重新添加的成员。</summary>
    internal RemoteLogonState Read()
    {
        verify();
        if (marked())
        {
            if (inGroup(false)) return RemoteLogonState.Managed;
            mark(false);
        }
        return inGroup(true) ? RemoteLogonState.External : RemoteLogonState.Off;
    }

    /// <summary>不接管已有权限。写入后重新读组和登记；无法确认结果时保留现场，不猜测或反向改组。</summary>
    internal RemoteLogonState Set(bool enabled)
    {
        var before = Read();
        if (enabled == (before != RemoteLogonState.Off)) return before;
        if (before == RemoteLogonState.External) throw new InvalidOperationException(UiText.RemoteLogonExternal);

        verify();
        if (!enabled) Remove();
        // 查询后有人抢先加组时，Windows 返回“已是成员”，此时不能写入 Sidetto 的登记。
        else if (!update(true))
        {
            if (Read() == RemoteLogonState.External) return RemoteLogonState.External;
            throw new InvalidOperationException(UiText.LocalChanged);
        }
        try
        {
            if (enabled)
            {
                if (!inGroup(false)) throw new InvalidOperationException(UiText.LocalChanged);
                mark(true);
            }
            var after = Read();
            // 撤销直接成员身份后可能仍有间接权限，继续显示为由 Windows 管理。
            if (enabled != (after == RemoteLogonState.Managed))
                throw new InvalidOperationException(UiText.LocalChanged);
            return after;
        }
        catch (Exception ex) when (AccountCleanup.Recoverable(ex))
        {
            throw new InvalidOperationException(UiText.RemoteLogonPartial, ex);
        }
    }

    /// <summary>先清登记再移出组，避免移除后进程中断留下旧标记。系统拒绝且仍能核实原身份时才恢复登记。</summary>
    private void Remove()
    {
        if (!marked() || !inGroup(false)) throw new InvalidOperationException(UiText.RemoteLogonExternal);
        mark(false);
        try
        {
            if (!update(false)) throw new InvalidOperationException(UiText.LocalChanged);
        }
        catch (Exception ex) when (AccountCleanup.Recoverable(ex))
        {
            verify();
            if (inGroup(false)) mark(true);
            throw;
        }
    }
}
