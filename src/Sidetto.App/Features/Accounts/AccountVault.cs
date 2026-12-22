// 文件职责：只给主桌面账户保留旧版目标；模拟测试可替换存储，不访问 Windows 凭据管理器。
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed record LoginEntry(Func<bool> HasSavedCredentials, Func<WindowsChildSessionCredentials?> Read,
    Action<WindowsChildSessionCredentials> Save, Action Delete);

internal sealed class AccountVault(Func<string?, LoginEntry> open)
{
    /// <summary>独立账户没有回退路径；选择同名新用户也不会读取旧 SID 的条目。</summary>
    internal LoginEntry For(SessionAccounts accounts)
    {
        if (accounts.Problem != null) throw new InvalidOperationException(accounts.Problem);
        return open(accounts.Separate ? accounts.Selected.Sid : null);
    }

    /// <summary>沿用旧版凭据管理器与其迁移规则。</summary>
    internal static AccountVault Windows(WindowsChildSessionCredentialStore desktop) => new(sid =>
    {
        var store = sid == null ? desktop : desktop.ForIndependentAccount(sid);
        return new(store.HasSavedCredentials, store.Read, store.Save, store.Delete);
    });
}
