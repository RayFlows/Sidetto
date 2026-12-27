// 文件职责：交互卸载在同一进程内核对、确认和删除独立账户。命令行不接受待删名单，也不能跳过确认。
using System.Diagnostics;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;

namespace Sidetto.App;

internal enum UninstallChoice { Keep, Delete, Cancel }

internal sealed record UninstallResult(int Code, LoginAccount[] Removed, LoginAccount[] Remaining,
    string? Error = null, bool OfferManualRemoval = false);

internal sealed class IndependentAccountUninstaller(ILocalAccounts local, ISessionInspector inspector,
    AccountVault vault, Action<LoginAccount, bool> checkRemovable, Func<int> restore, AccountCleanup? cleanup = null)
{
    internal const int RestoreFailed = 1, Stopped = 2;

    /// <summary>把名单固定在确认时的 SID。恢复失败或身份变化时取消；部分成功后只报告剩余账户。</summary>
    internal UninstallResult Prepare(Func<IReadOnlyList<LoginAccount>, UninstallChoice> choose)
    {
        var pending = local.Registered.ToList();
        List<LoginAccount> removed = [];
        UninstallChoice choice = pending.Count == 0 ? UninstallChoice.Keep : choose(pending.ToArray());
        if (choice is not (UninstallChoice.Keep or UninstallChoice.Delete)) return new(Stopped, [], pending.ToArray());
        bool checkingOrDeleting = false;
        try
        {
            var state = new SessionAccounts(local);
            IReadOnlyList<LocalProfile>? verified = null;
            if (choice == UninstallChoice.Delete)
            {
                checkingOrDeleting = true;
                VerifyRemaining();
                verified = state.Profiles;
                foreach (var account in pending) checkRemovable(account, Role(account));
            }
            checkingOrDeleting = false;
            if (restore() != 0) return new(RestoreFailed, [], pending.ToArray());
            if (choice == UninstallChoice.Keep) return new(0, [], pending.ToArray());

            while (pending.Count > 0)
            {
                checkingOrDeleting = true;
                LoginAccount target = pending[0];
                VerifyRemaining();
                bool administrator = Role(target);
                checkRemovable(target, administrator);
                string? previous = local.SelectedSid;
                state.Select(target);
                try { state.Delete(target, administrator, vault, cleanup); }
                finally
                {
                    // 系统拒绝删除时还原原选择；已删除但清理有错时不能再把它列作待删账户。
                    if (state.Separate)
                    {
                        if (local.SelectedSid == target.Sid) local.SelectedSid = previous;
                    }
                    else
                    {
                        // 删除后清理失败只能重试清理，不能把它解释成需要用户手动删除。
                        checkingOrDeleting = false;
                        removed.Add(target);
                        pending.RemoveAt(0);
                    }
                }
            }
            return new(0, removed.ToArray(), []);

            void VerifyRemaining()
            {
                var parent = inspector.GetCurrentSession();
                if (!parent.IsDesktopReady) throw new InvalidOperationException(UiText.OwnerMismatch);
                state.Refresh(parent, inspector.TryGetChildSession());
                if (state.HasSession) throw new InvalidOperationException(UiText.SessionBlocked);
                if (state.Problem != null) throw new InvalidOperationException(state.Problem);
                // 恢复期间第二项也可能被改动；在删除第一项之前就要发现。
                if (state.Profiles.Count != pending.Count ||
                    state.Profiles.Any(p => !p.Administrator.HasValue || !pending.Contains(p.Account)
                        || (verified != null && !verified.Contains(p))))
                    throw new InvalidOperationException(UiText.LocalChanged);
            }

            bool Role(LoginAccount account) => state.Profiles.FirstOrDefault(p => p.Account == account)?.Administrator
                ?? throw new InvalidOperationException(UiText.LocalChanged);
        }
        catch (Exception ex) when (AccountCleanup.Recoverable(ex))
        {
            return new(Stopped, removed.ToArray(), pending.ToArray(), ex.Message, checkingOrDeleting);
        }
    }

    /// <summary>仅供交互卸载使用。普通权限不提权；静默卸载仍只调用原来的启动项恢复入口。</summary>
    internal static int Run()
    {
        if (!StartupElevation.IsAdministrator()) return Stopped;
        try
        {
            var local = new WindowsLocalAccounts(StartupElevation.SettingsKey);
            using var instance = DesktopInstance.TryAcquireQuietly(DesktopInstance.Name(local.Desktop.Sid, AppContext.BaseDirectory));
            if (instance == null) throw new InvalidOperationException(UiText.UninstallAppRunning);
            var inspector = new WindowsSessionInspector();
            var parent = inspector.GetCurrentSession();
            if (parent.IsChildSession || !local.Matches(local.Desktop, parent.Id))
                throw new InvalidOperationException(UiText.OwnerMismatch);
            // 上次可能已删除账户但没清完授权。直接重试卸载时也应能补做，不要求先打开客户端。
            List<string> failures = [];
            AccountCleanup.Retry(local, failures.Add);
            if (failures.Count > 0 && MessageBox.Show(
                    string.Format(UiText.UninstallCleanupWarning, string.Join("\n", failures)), Program.DisplayName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return Stopped;
            var service = new IndependentAccountUninstaller(local, inspector,
                AccountVault.Windows(new WindowsChildSessionCredentialStore()), local.CheckRemovable,
                () => IndependentStartupTool.RestoreCurrentStartup());
            return Finish(service.Prepare(Confirm), (details, offer) =>
                MessageBox.Show(details, Program.DisplayName, offer ? MessageBoxButtons.YesNo : MessageBoxButtons.OK,
                    MessageBoxIcon.Warning, offer ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1)
                    == DialogResult.Yes, OpenAccountSettings);
        }
        catch (Exception ex) when (AccountCleanup.Recoverable(ex))
        {
            MessageBox.Show(ex.Message, Program.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return Stopped;
        }
    }

    /// <summary>用户仍要删除时，只打开系统的账户列表。卸载保持中止，原确认不延续到下一次卸载。</summary>
    internal static int Finish(UninstallResult result, Func<string, bool, bool> report, Action openAccounts)
    {
        if (result.Error == null) return result.Code;
        string details = result.Error;
        if (result.Removed.Length > 0) details += "\n\n" + string.Format(UiText.UninstallRemoved, Names(result.Removed));
        if (result.Remaining.Length > 0) details += "\n\n" + string.Format(UiText.UninstallRemaining, Names(result.Remaining));
        bool offer = result.Code == Stopped && result.OfferManualRemoval && result.Remaining.Length > 0;
        if (offer) details += "\n\n" + UiText.UninstallManualRemoval;
        if (report(details, offer) && offer) openAccounts();
        return result.Code;
    }

    /// <summary>通过桌面打开 Windows 设置，不向系统传递待删账户、SID 或操作命令。</summary>
    private static void OpenAccountSettings()
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var request = Process.Start(new ProcessStartInfo(explorer)
        {
            UseShellExecute = false,
            ArgumentList = { "ms-settings:otherusers" }
        });
    }

    /// <summary>用登记中的本机账户全名显示范围，不传入口令或其他账户信息。</summary>
    private static string Names(IEnumerable<LoginAccount> accounts) =>
        string.Join(Environment.NewLine, accounts.Select(account => account.Qualified));

    /// <summary>回车保留账户，取消终止卸载。</summary>
    private static UninstallChoice Confirm(IReadOnlyList<LoginAccount> accounts) =>
        MessageBox.Show(string.Format(UiText.UninstallDeleteAccounts, Names(accounts)), Program.DisplayName,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) switch
        {
            DialogResult.Yes => UninstallChoice.Delete,
            DialogResult.No => UninstallChoice.Keep,
            _ => UninstallChoice.Cancel
        };

    /// <summary>主程序取得实例锁后只补做已删除账户的清理，失败保留待处理项。</summary>
    internal static void RetryCleanup(Action<string> report)
    {
        try
        {
            if (!StartupElevation.IsAdministrator()) return;
            var local = new WindowsLocalAccounts(StartupElevation.SettingsKey);
            if (!AccountCleanup.HasPending(local)) return;
            var parent = new WindowsSessionInspector().GetCurrentSession();
            if (parent.IsChildSession || !local.Matches(local.Desktop, parent.Id)) return;
            AccountCleanup.Retry(local, report);
        }
        catch (Exception ex) when (AccountCleanup.Recoverable(ex)) { report(ex.Message); }
    }
}
