// 文件职责：主桌面根据 Windows 归属和当前账户登记回答助手与登录代理的会话查询，不授予任何操作权限。
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal sealed class ChildSessionOwner(ILocalAccounts local, ISessionInspector inspector, LoginAccount account, SessionId? expected)
{
    /// <summary>每条独立连接新建判定对象。未提交连接前没有子会话编号，由首次核实的请求绑定。</summary>
    internal static ChildSessionOwner ForWindows(LoginAccount account, SessionId? expected) =>
        new(new WindowsLocalAccounts(StartupElevation.SettingsKey), new WindowsSessionInspector(), account, expected);

    /// <summary>按请求读取实时状态，账户被替换、子会话改变或查询失败时保留 Windows 正常登录行为。</summary>
    internal uint? Check()
    {
        try
        {
            var child = inspector.TryGetChildSession();
            if (child == null || expected.HasValue && child.Id != expected ||
                child.ConnectionState is not (SessionConnectionState.Active or SessionConnectionState.Connected)) return null;
            var accounts = new SessionAccounts(local);
            accounts.Refresh(inspector.GetCurrentSession(), child);
            if (accounts.Problem != null || !accounts.Separate || accounts.Selected != account || accounts.Existing != child.Id)
                return null;
            expected ??= child.Id;
            return child.Id.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return null; }
    }
}
