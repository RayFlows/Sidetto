// 文件职责：主桌面、助手和恢复入口共用个人启动规则。扫描和修改始终由独立账户本人身份执行。
using Sidetto.StartupGate;
using Sidetto.SessionIdentity;
using Sidetto.Core.Platform.Windows;

namespace Sidetto.App;

internal static class IndependentStartupTool
{
    /// <summary>独立账户只管理自己的 Run、启动文件夹和普通登录任务，恢复按备份定位。</summary>
    internal static StartupRegistrations Registrations() => new(
        gateDirectory: Path.Combine(UserDataMigration.Root, Dispatcher.IndependentDirectory), personalOnly: true);

    /// <summary>主桌面和助手都在目标普通账户中补充只读项，额外读取不改变个人规则及其清单编号。</summary>
    internal static IEnumerable<StartupEntry> ReadAdditional(StartupRegistrations registrations) =>
        registrations.ReadAdditionalEntries().Where(IsAdditional);

    /// <summary>只接受已知来源的只读显示行。一次性和策略登记没有对应的 Windows 启用标记。</summary>
    internal static bool IsAdditional(StartupEntry item)
    {
        if (item.Blocked || item.Fingerprint != null || item.RequiresAdmin || item.LegacyGate ||
            string.IsNullOrWhiteSpace(item.ReadOnlyReason)) return false;
        return (item.Source, item.Detail) switch
        {
            ("CommonStartup", "StartupFolder") => true,
            ("LocalMachine", "Run (Registry64)" or "Run (Registry32)") => true,
            ("CurrentUser" or "LocalMachine", "RunOnce (Registry64)" or @"Policies\Explorer\Run (Registry64)") =>
                item.WindowsEnabled == null,
            ("LocalMachine", "RunOnce (Registry32)" or @"Policies\Explorer\Run (Registry32)") =>
                item.WindowsEnabled == null,
            _ => false
        };
    }

    /// <summary>只有目标用户实际核验过的个人登录任务才可参与开关；主桌面接收的编号行没有真实任务位置。</summary>
    internal static bool IsPersonalTask(StartupEntry item) =>
        item is { Source: "Task", RequiresAdmin: false, LegacyGate: false, Fingerprint: not null } &&
        (item.Blocked || item is { WindowsEnabled: true, ReadOnlyReason: null }) &&
        PersonalTaskRestore.ValidPath(item.Detail, item.Name);

    /// <summary>每次设置跳过时重新核验所在会话。恢复已经托管的个人入口不要求主桌面在线。</summary>
    internal static StartupEntry Change(StartupRegistrations registrations, StartupEntry entry, Func<bool> verified)
    {
        if (!(StartupRegistrations.IsPersonal(entry) || IsPersonalTask(entry)) || !entry.Blocked && !verified())
            throw new InvalidOperationException(UiText.IndependentStartupUnavailable);
        return registrations.SetAllowed(entry, entry.Blocked);
    }

    /// <summary>卸载前分别还原当前 Windows 用户的两套启动规则；任一失败时通知卸载程序保留恢复文件。</summary>
    internal static int RestoreCurrentStartup(Func<int>? desktop = null, Func<int>? independent = null)
    {
        bool shared = TryRestore(desktop ?? (() => new StartupRegistrations().RestoreAll()));
        bool personal = TryRestore(independent ?? (() => Registrations().RestoreAll()));
        return shared && personal ? 0 : 1;

        static bool TryRestore(Func<int> restore)
        {
            try { return restore() == 0; }
            catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException) { return false; }
        }
    }

    /// <summary>独立工具只使用本次交互登录的普通身份。单独登录 Windows 时可以恢复已有规则。</summary>
    internal static int Run(Form? owner = null)
    {
        if (owner == null) ApplicationConfiguration.Initialize();
        try
        {
            var local = new WindowsLocalAccounts(StartupElevation.SettingsKey);
            var session = new WindowsSessionInspector().GetCurrentSession();
            if (StartupElevation.IsAdministrator() || !local.Matches(local.Desktop, session.Id))
            {
                MessageBox.Show(UiText.StartupToolAsUser, UiText.StartupApps, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            var registrations = Registrations();
            using var editor = new IndependentStartupEditor(local.Desktop.Name, registrations, () => ChildSessionProof.IsIndependent(false));
            if (owner == null) Application.Run(editor);
            else editor.ShowDialog(owner);
            return 0;
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        {
            MessageBox.Show(ex.Message, UiText.StartupApps, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
