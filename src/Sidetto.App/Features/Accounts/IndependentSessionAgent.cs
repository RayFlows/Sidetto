// 文件职责：为独立账户的快捷键、游戏鼠标和助手提供相同的全机安装检查与子会话归属核验。
using System.Security.Principal;
using Microsoft.Win32;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Processes;

namespace Sidetto.App;

internal static class IndependentSessionAgent
{
    /// <summary>只判断当前程序是否来自全机安装并带有代理。便携版仍可在连接前选择原生模式。</summary>
    internal static bool Installed()
    {
        try
        {
            using var machine = Registry.LocalMachine.OpenSubKey(DesktopRestart.UninstallKey);
            return machine?.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string path
                && MatchesInstallation(path);
        }
        catch (SystemException) { return false; }
    }

    /// <summary>代理必须与正在运行的正式主程序同目录，拒绝其他副本、个人安装和缺失文件。</summary>
    private static bool MatchesInstallation(string path) =>
        DesktopRestart.IsInstalledDirectory(path, AppContext.BaseDirectory) &&
        string.Equals(Environment.ProcessPath, Path.Combine(path, "Sidetto.exe"), StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(path, "Sidetto.SessionAgent.exe"));

    /// <summary>在通道工作线程复核安装权限、主桌面身份、账户登记和子会话归属，避免在窗口线程枚举目录权限。</summary>
    internal static IndependentSessionTarget Target(SessionId target, LoginAccount account)
    {
        var identity = new SecurityIdentifier(account.Sid);
        return new IndependentSessionTarget(identity, () =>
        {
            var installation = UpdateInstallation.Read(DesktopRestart.UninstallKey);
            if (!installation.Machine || !MatchesInstallation(installation.Directory))
                throw new ChildProcessLaunchException("IndependentAgentInstall", UiText.IndependentAgentInstall);
            return ChildSessionOwner.ForWindows(account, target).Check();
        });
    }
}
