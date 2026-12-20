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
        if (args is not ([] or ["--repair"])) return InstallWorker.Run(args);
        ApplicationConfiguration.Initialize();
        using var window = new RepairWindow(ReleaseUpdateFeed.FromBuild(), new UpdatePreferences(StartupElevation.SettingsKey));
        if (window.ShowDialog() != DialogResult.OK || window.Handoff == null) return 0;
        try { window.Handoff.Commit(); return 0; }
        catch (IOException)
        {
            MessageBox.Show("修复未能开始，请重新打开修复工具。", "Sidetto 修复工具", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
