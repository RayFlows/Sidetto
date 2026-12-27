/*
 * 文件职责：为安装验收准备一条在子会话中关闭的独立 Run 登记，由同一个卸载恢复实现还原它。
 * 隔离范围：所有位置都从验收 GUID 派生，只操作本次试装的登记、程序副本和备份。
 */
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;

namespace Sidetto.App.FrameCheck;

internal static class StartupUninstallFixture
{
    /// <summary>安装验收只加载首页，真实用户的配置、子会话和登录状态均不参与。</summary>
    internal static int ShowHome(Guid id)
    {
        string key = $@"Software\Sidetto.Tests\Installer-{id:N}";
        string registration = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{id:D}}}_is1";
        string root = Directory.CreateTempSubdirectory("Sidetto.Installer.").FullName;
        try
        {
            DisplayLanguage.Apply(DisplayLanguage.Read(key, initialize: true, registration: registration));
            var sessions = new Program.FirstUseSessions();
            var vault = new AccountVault(_ => new(() => false, () => null,
                _ => throw new NotSupportedException(), () => throw new NotSupportedException()));
            using var client = new HttpClient();
            using var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore($"Sidetto.Tests.{id:N}"),
                root, pollSessions: false, sessionInspector: sessions, settingsKey: key,
                updateFeed: new ReleaseUpdateFeed(client, "1.0.0", null), localAccounts: new FrameAccounts(),
                vault: vault, accountHome: true, registerDesktopKeys: false, enableChildSessions: sessions.EnableAsync,
                signOutSession: _ => throw new NotSupportedException(), requestPreviewConnection: _ => throw new NotSupportedException(),
                readRemoteApps: () => default);
            Program.DrainLogOnDispose(window);
            bool ready = false;
            window.Shown += (_, _) =>
            {
                // 新版主窗标题只有品牌名。另核对账户首页实际可见，不允许试装期间误操作里面的工具。
                var home = window.Controls.Find("AccountHome", true).Single();
                ready = home.Visible && window.Text == Sidetto.App.Program.DisplayName;
                home.Enabled = false;
            };
            Application.Run(window);
            return ready ? 0 : 1;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>分别在卸载前、卸载中和卸载后运行。最后核对类型和原命令，并清理专属测试位置。</summary>
    internal static int Run(string action, Guid id)
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.UninstallFixture", id.ToString("N"));
        string key = @"Software\Sidetto.Tests\" + id.ToString("N");
        string gate = Path.Combine(root, "Gate");
        string target = Path.Combine(root, "fixture.exe");
        string command = $"\"{target}\" /?";
        // 只测临时 Run 登记的备份和还原。禁止沿正常恢复路径枚举本机计划任务。
        var rules = new StartupRegistrations(key, gate, Path.Combine(root, "Startup"), Path.Combine(root, "Common"),
            personalOnly: true);
        switch (action)
        {
            case "prepare":
                if (Directory.Exists(root)) throw new IOException("临时启动目录已被占用。");
                Directory.CreateDirectory(root);
                File.Copy(Path.Combine(Environment.SystemDirectory, "sort.exe"), target);
                using (var run = Registry.CurrentUser.CreateSubKey(key + @"\Run"))
                    run.SetValue("试装启动项", command, RegistryValueKind.ExpandString);
                return rules.SetAllowed(rules.ReadEntries().Single(), false).Blocked ? 0 : 1;
            case "restore":
                return rules.RestoreAll();
            case "verify":
                using (var run = Registry.CurrentUser.OpenSubKey(key + @"\Run"))
                {
                    if (run?.GetValue("试装启动项", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string != command
                        || run.GetValueKind("试装启动项") != RegistryValueKind.ExpandString) return 1;
                }
                Registry.CurrentUser.DeleteSubKeyTree(key);
                Directory.Delete(root, recursive: true);
                return 0;
            default: return 2;
        }
    }
}
