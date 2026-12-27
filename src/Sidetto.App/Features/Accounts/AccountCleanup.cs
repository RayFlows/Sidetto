// 文件职责：账户页和卸载入口共用的删除后清理。只保存已经删除的 SID 与剩余任务，不保存密码或待删名单。
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed record PendingAccountCleanup(LoginAccount Account, string[] Folders,
    bool Registration = false, bool Credential = true, bool Selection = true,
    bool Preferences = true, bool Wallpaper = true)
{
    internal bool Done => !Registration && !Credential && !Selection && !Preferences && !Wallpaper && Folders.Length == 0;
}

internal sealed class AccountCleanup(
    Func<string[]> captureFolders,
    Action<string, string> revoke,
    Func<string, bool> removePreferences,
    Func<string, bool> removeWallpaper,
    Action<PendingAccountCleanup> persist)
{
    /// <summary>无平台扩展的账户实现只管理凭据、选择和登记，不访问 Windows 设置或 ACL。</summary>
    internal static AccountCleanup For(ILocalAccounts local) => local is WindowsLocalAccounts windows
        ? Windows(windows)
        : new(() => [], (_, _) => { }, _ => true, _ => true, _ => { });

    /// <summary>删除前取得实际目录，尚未打开工作区也读取原配置；损坏或无法核实时不开始删除。</summary>
    internal PendingAccountCleanup Prepare(LoginAccount account) => new(account, captureFolders());

    /// <summary>只在 Windows 确认删除后执行。一个项目失败不会中断其余项目，保存未完成的目录和操作。</summary>
    internal void Complete(ILocalAccounts local, PendingAccountCleanup work, Action deleteCredential, bool retry = false)
    {
        string sid = work.Account.Sid;
        if (sid == local.Desktop.Sid) throw new InvalidOperationException(UiText.OwnerMismatch);
        List<string> errors = [];
        // 已过不可逆的删除步骤，即使随后进程退出也能继续清理。绝不把“待删除账户”落盘。
        if (!retry) Attempt(() => persist(work), UiText.CleanupSaveFailed);
        if (work.Registration) errors.Add(UiText.LocalRegistrationLeft);
        if (work.Credential && Attempt(deleteCredential, UiText.LocalCredentialLeft))
            work = work with { Credential = false };
        if (work.Selection && Attempt(() =>
            {
                if (local.SelectedSid == sid) local.SelectedSid = local.Desktop.Sid;
            }, UiText.LocalSelectFailed)) work = work with { Selection = false };
        if (work.Preferences && Attempt(() => Require(removePreferences(sid)), UiText.AccountPreferencesCleanup))
            work = work with { Preferences = false };
        if (work.Wallpaper && Attempt(() => Require(removeWallpaper(sid)), UiText.CleanupWallpaperFailed))
            work = work with { Wallpaper = false };

        List<string> remaining = [];
        foreach (string path in work.Folders)
        {
            try { revoke(path, sid); }
            catch (Exception ex) when (Recoverable(ex))
            {
                remaining.Add(path);
                errors.Add(string.Format(UiText.WorkspaceAclCleanupFailed, path, ex.Message));
            }
        }
        work = work with { Folders = remaining.ToArray() };
        Attempt(() => persist(work), UiText.CleanupSaveFailed);
        if (errors.Count > 0)
            throw new InvalidOperationException(UiText.LocalDeleted + "\n" + string.Join("\n", errors));

        bool Attempt(Action action, string failure)
        {
            try { action(); return true; }
            catch (Exception ex) when (Recoverable(ex)) { errors.Add(failure); return false; }
        }

        static void Require(bool success)
        {
            if (!success) throw new InvalidOperationException();
        }
    }

    /// <summary>不允许用普通用户可写的配置指定撤销权限的 SID 和路径。只由管理员进程记录自己的待清理项。</summary>
    private static string PendingKey(string owner) => $@"SOFTWARE\Sidetto\PendingAccountCleanup\{owner}";

    /// <summary>只读工作区配置，不触发打开页面时的迁移恢复、权限修复或默认目录创建。</summary>
    internal static AccountCleanup Windows(WindowsLocalAccounts local)
    {
        var platform = new WindowsWorkspacePlatform();
        var security = new WindowsWorkspaceSecurity();
        var store = new WorkspaceConfigStore(platform, security, new WorkspaceGate(WorkspaceGate.DefaultMutexName), (_, _) => { });
        var access = new WorkspaceAccessService(platform, security, () => throw new InvalidOperationException(), (_, _) => { });
        var preferences = new AccountPreviewPreferences(local.SettingsKey);
        return new(() =>
            {
                // 能写入重试记录再开始删除。读取时持有与切换工作区相同的锁。
                using var key = Registry.LocalMachine.CreateSubKey(PendingKey(local.Desktop.Sid));
                return store.Gate.RunAsync(store.CleanupPathsCore).GetAwaiter().GetResult();
            },
            (folder, sid) => store.Gate.RunAsync(() => access.RemoveAccountAccess(folder, store.PublicRoot, sid))
                .GetAwaiter().GetResult(),
            preferences.RemoveAccount,
            sid => SessionWallpaper.Remember(local.SettingsKey, sid, false),
            work =>
            {
                using var key = Registry.LocalMachine.CreateSubKey(PendingKey(local.Desktop.Sid));
                if (work.Done) key.DeleteValue(work.Account.Sid, throwOnMissingValue: false);
                else key.SetValue(work.Account.Sid, JsonSerializer.Serialize(work));
            });
    }

    /// <summary>正常启动时没有待处理记录就不再查询会话。</summary>
    internal static bool HasPending(WindowsLocalAccounts local)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PendingKey(local.Desktop.Sid));
        return key?.ValueCount > 0;
    }

    /// <summary>仅处理当前主桌面账户自己的记录。永远不重试删除账户，不按同名新用户重新解析目标。</summary>
    internal static void Retry(WindowsLocalAccounts local, Action<string> report)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PendingKey(local.Desktop.Sid));
        if (key == null || key.ValueCount == 0) return;
        var cleanup = Windows(local);
        foreach (string sid in key.GetValueNames())
        {
            try
            {
                if (key.GetValue(sid) is not string json ||
                    JsonSerializer.Deserialize<PendingAccountCleanup>(json) is not { Account: { } account, Folders: not null } work ||
                    account.Sid != sid || account.Domain != Environment.MachineName || sid == local.Desktop.Sid ||
                    new SecurityIdentifier(sid).Value != sid)
                    throw new InvalidOperationException(UiText.LocalChanged);
                if (work.Registration) local.RetryRegistration(account);
                if (local.Registered.Any(a => a.Sid == sid)) throw new InvalidOperationException(UiText.LocalChanged);
                cleanup.Complete(local, work with { Registration = false },
                    () => new WindowsChildSessionCredentialStore().ForIndependentAccount(sid).Delete(), retry: true);
            }
            catch (Exception ex) when (Recoverable(ex)) { report(ex.Message); }
        }
    }

    /// <summary>与账户页共用的预期失败范围。</summary>
    internal static bool Recoverable(Exception ex) =>
        WorkspaceConfigStore.IsRecoverable(ex) || ex is InvalidDataException or JsonException or TimeoutException;
}
