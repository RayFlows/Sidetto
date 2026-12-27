// 文件职责：只给主桌面账户保留旧版目标；模拟测试可替换存储，不访问 Windows 凭据管理器。
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed record LoginEntry(Func<bool> HasSavedCredentials, Func<WindowsChildSessionCredentials?> Read,
    Action<WindowsChildSessionCredentials> Save, Action Delete);

internal sealed class AccountVault(Func<string?, LoginEntry> open)
{
    // Windows 报告写入成功，但回读失败时，本窗口不能自动提交可能仍是旧密码的条目。
    private readonly HashSet<string> _unconfirmed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>独立账户没有回退路径；选择同名新用户也不会读取旧 SID 的条目。</summary>
    internal LoginEntry For(SessionAccounts accounts)
    {
        if (!accounts.Access.Verified) throw new InvalidOperationException(accounts.Problem ?? UiText.OwnerMismatch);
        return open(accounts.Separate ? accounts.Selected.Sid : null);
    }

    /// <summary>连接只取当前账户的保存项。回读异常后仍可在凭据页手动清除或重新保存。</summary>
    internal WindowsChildSessionCredentials? ReadForConnection(SessionAccounts accounts)
    {
        var entry = For(accounts);
        if (_unconfirmed.Contains(accounts.Selected.Sid))
            throw new InvalidDataException(UiText.CredentialReadbackFailed);
        return accounts.Check(entry.Read());
    }

    /// <summary>写入后从同一入口回读。主桌面沿用旧目标，独立账户按 SID 隔离，不额外尝试登录。</summary>
    internal void Save(SessionAccounts accounts, WindowsChildSessionCredentials credentials)
    {
        var target = accounts.Selected;
        var session = accounts.Existing;
        var entry = For(accounts);
        entry.Save(accounts.Check(credentials)!);
        _unconfirmed.Add(target.Sid);
        accounts.Require(target, session);
        using var saved = accounts.Check(entry.Read());
        if (saved == null || !WindowsChildSessionCredentialStore.Matches(credentials, saved))
            throw new InvalidDataException(UiText.CredentialReadbackFailed);
        _unconfirmed.Remove(target.Sid);
    }

    /// <summary>仅在当前保存项删除成功后撤销对应的回读异常标记。</summary>
    internal void Delete(SessionAccounts accounts)
    {
        var target = accounts.Selected;
        For(accounts).Delete();
        _unconfirmed.Remove(target.Sid);
    }

    /// <summary>沿用旧版凭据管理器与其迁移规则。</summary>
    internal static AccountVault Windows(WindowsChildSessionCredentialStore desktop) => new(sid =>
    {
        var store = sid == null ? desktop : desktop.ForIndependentAccount(sid);
        return new(store.HasSavedCredentials, store.Read, store.Save, store.Delete);
    });
}
