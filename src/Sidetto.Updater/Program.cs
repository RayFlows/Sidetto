/*
 * 文件职责：从开始菜单或直接双击打开独立修复工具。更新交接时沿用原来的无窗口入口。
 */
using Sidetto.App;

namespace Sidetto.Updater;

internal static class Program
{
    /// <summary>用户确认后才提交修复，工作进程等本窗口退出再覆盖安装目录。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        // 安装后用户可能先打开修复工具。在保存下载来源之前记住安装语言，避免被当作旧版配置。
        bool interactive = args is [] or ["--repair"];
        DisplayLanguage.Apply(DisplayLanguage.Read(StartupElevation.SettingsKey, StartupElevation.LegacySettingsKey,
            initialize: interactive, registration: DesktopRestart.UninstallKey));
        if (!interactive) return InstallWorker.Run(args);
        ApplicationConfiguration.Initialize();
        using var window = new RepairWindow(ReleaseUpdateFeed.FromBuild(), new UpdatePreferences(StartupElevation.SettingsKey));
        if (window.ShowDialog() != DialogResult.OK || window.Handoff == null) return 0;
        try { window.Handoff.Commit(); return 0; }
        catch (IOException)
        {
            MessageBox.Show(UiText.StartRepairError, UiText.RepairTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
