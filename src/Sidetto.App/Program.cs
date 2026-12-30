/*
 * 文件名称：Program.cs
 * 文件职责：
 *   启动 Sidetto 官方 Windows Forms 桌面应用，分派维护命令并管理进程级服务。
 *
 * 运行约束：
 *   - 使用 STA 线程创建并运行 Windows RDP ActiveX 控件。
 *   - 不在启动时创建、连接、启用或注销任何会话。
 *   - 主窗口按用户的会话恢复偏好处理已连接子会话的远程断开通知。
 */

using System.Security.Principal;
using System.Windows.Forms;
using Sidetto.Windows.Platform.Windows;

namespace Sidetto.App;

/// <summary>
/// Sidetto.App 的进程入口。
/// </summary>
internal static class Program
{
    internal const string DisplayName = "Sidetto";

    /// <summary>为两个预览入口设置同一应用名和多尺寸窗口图标，窗体释放时归还图标资源。</summary>
    internal static void ApplyIdentity(Form window)
    {
        using Stream stream = typeof(Program).Assembly.GetManifestResourceStream("Sidetto.App.Sidetto.ico")
            ?? throw new InvalidDataException(string.Format(UiText.IconMissing, DisplayName));
        Icon icon = new(stream);
        window.Icon = icon;
        window.Text = DisplayName;
        window.Disposed += (_, _) => icon.Dispose();
    }

    /// <summary>
    /// 用户启动时显示预览窗口。处理启用按钮发出的固定命令时，只返回系统操作结果。
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        int result = Run(args, out bool restart);
        if (!restart) return result;
        // Run 返回时已释放单实例事件、快捷键订阅和启动项代理，新窗口可以正常接手。
        try
        {
            DesktopRestart.Reopen(standard: false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            PaperDialog.Tell(null, UiText.RestartFailed, UiText.LanguageRetry, error: true);
            return 1;
        }
    }

    /// <summary>只有用户确认语言重启并且窗口已正常退出时，才通知入口重新启动。</summary>
    private static int Run(string[] args, out bool restart)
    {
        restart = false;
        DisplayLanguage.Apply(DisplayLanguage.Read(StartupElevation.SettingsKey, StartupElevation.LegacySettingsKey,
            registration: DesktopRestart.UninstallKey));
        if (args is [_, var pipe, ..] && pipe.StartsWith("Sidetto.Repair.", StringComparison.Ordinal) &&
            Path.GetFileName(Environment.ProcessPath) == "Sidetto.Updater.exe")
            return Updater.InstallWorker.Run(args);
        if (args is [AssistantLink.Argument, ..]) return 1;
        if (args is [ChildSessionEnableCommand.Argument]) return ChildSessionEnableCommand.EnableOnce();
        string sid;
        string? startupNotice = null;
        bool elevated = StartupElevation.IsAdministrator();
        using (var identity = WindowsIdentity.GetCurrent())
        {
            sid = identity.User?.Value ?? throw new InvalidOperationException(UiText.UserUnknown);
            if (args.Length == 0 && !elevated)
            {
                try
                {
                    if (DesktopRestart.TryOpenPending(DesktopRestart.UninstallKey, Environment.ProcessPath!, identity)) return 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
                {
                    startupNotice = string.Format(UiText.RestartFallback, ex.Message);
                }
            }
        }
        if (args is ["--prepare-uninstall"]) return IndependentAccountUninstaller.Run();
        if (args is ["--restore-startup-items"] or ["--restore-startup-items", "--silent"])
            return RestoreForUninstall(sid, args.Length == 1);
        if (args is ["--authorized-restore", var expected])
            return expected == sid && StartupElevation.IsAdministrator() ? IndependentStartupTool.RestoreCurrentStartup() : 1;
        if (args is [StartupProfilePipe.Argument, ..]) return StartupProfilePipe.RunAsync(args).GetAwaiter().GetResult();
        if (args is ["--startup-apps"]) return IndependentStartupTool.Run();
        if ((args is [] or ["--standard"] or ["--classic"]) && ChildAssistantEntry.OpenIfChild()) return 0;
        // 桌面交接与授权各有独立的失败原因，同时发生时保留两条诊断。
        Action<string> recordNotice = message => startupNotice = startupNotice == null ? message : $"{startupNotice} {message}";
        string instanceName = DesktopInstance.Name(sid, AppContext.BaseDirectory);
        var route = StartupElevation.Choose(args, elevated, sid,
            (classicMode, user) => DesktopInstance.RequestOnce(instanceName,
                () => StartupElevation.Request(classicMode, user, message =>
                {
                    // 取消本身就是退出指令，不再弹第二个确认框。其他失败需说明为什么没有打开。
                    if (message != UiText.ElevationCanceled)
                        MessageBox.Show(message, DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                })));
        if (route == StartupRoute.Exit) return 0;
        if (route == StartupRoute.DifferentAccount) return StartupElevation.DifferentAccountExitCode;
        using var instance = DesktopInstance.TryAcquire(instanceName);
        StartupElevation.ConfirmLaunch(args);
        if (instance == null) return 0;
        DisplayLanguage.Read(StartupElevation.SettingsKey, StartupElevation.LegacySettingsKey,
            initialize: true, registration: DesktopRestart.UninstallKey);
        ApplicationConfiguration.Initialize();
        // 助手、维护命令和等待 UAC 的启动器都不会走到这里。
        UserDataMigration.Run(sid, recordNotice);
        IndependentAccountUninstaller.RetryCleanup(recordNotice);
        var credentials = new WindowsChildSessionCredentialStore();
        try { credentials.MigrateLegacyEntry(); }
        catch (Exception ex) when (ActivityLogStore.IsFileError(ex) || ex is InvalidDataException or ArgumentException)
        { recordNotice(UiText.CredentialMigration); }
        // 在后台整理旧更新日志，让首屏显示与用户是否启用联网检查都不影响清理。
        _ = Task.Run(new UpdateDownload().RemoveExpiredLogs);
        // 完整客户端已核对管理员身份；未启动客户端时代理沿用原启动命令。
        using var assistantRoute = ChildAssistantEntry.Listen();
        using var startupBroker = new StartupSessionBroker();
        using var protectedBroker = new StartupSessionBroker(ProtectedStartupStore.Location);
        using var previousBroker = Directory.Exists(StartupRegistrations.LegacyGateDirectory)
            ? new StartupSessionBroker(StartupRegistrations.LegacyGateDirectory) : null;
        using var previousProtectedBroker = Directory.Exists(ProtectedStartupStore.LegacyLocation)
            ? new StartupSessionBroker(ProtectedStartupStore.LegacyLocation) : null;
        try
        {
            var failures = new StartupRegistrations().MigrateLegacy();
            if (failures.Count > 0) recordNotice(string.Format(UiText.StartupMigration, failures.Count));
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex))
        { recordNotice(UiText.StartupMigrationFailed); }

        // 两种界面的默认布局不同，分别记住各自的主窗口大小。
        bool classic = args.Contains("--classic");
        using Form window = classic ? new ClassicPreviewForm() : new ParchmentPreviewForm(credentials, accountHome: true);
        if (startupNotice != null)
        {
            if (window is ParchmentPreviewForm home) home.AppendLog(startupNotice, LogLevel.Warning);
            else if (window is ClassicPreviewForm classicHome) classicHome.AppendLog(startupNotice, LogLevel.Warning);
        }
        if (classic) WindowSizeMemory.Attach(window, StartupElevation.SettingsKey, "ClassicWindowSize");
        window.Shown += (_, _) => instance.Listen(() => RestoreWindow(window));
        try { Application.Run(window); }
        finally
        {
            // 消息循环已经结束，此时再等最后一批日志和分卷句柄，避免拖慢连接窗口或在重启时丢失记录。
            if (window is ParchmentPreviewForm active) active.CompleteLogging().GetAwaiter().GetResult();
        }
        restart = window is ParchmentPreviewForm { LanguageRestartRequested: true };
        return 0;
    }

    /// <summary>唤回消息由线程池收到，窗口状态只在 UI 线程修改。</summary>
    private static void RestoreWindow(Form window)
    {
        try
        {
            window.BeginInvoke(() =>
            {
                if (window.Disposing || window.IsDisposed) return;
                if (window is ParchmentPreviewForm home) home.RestoreFromLaunch();
                else
                {
                    if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                    window.Activate();
                }
            });
        }
        catch (InvalidOperationException) { /* 关窗时可能已经释放句柄。 */ }
    }

    /// <summary>仅在已有受保护规则且普通恢复未能完成时，通过 Windows 正常授权重试。静默卸载返回失败供上层处理。</summary>
    private static int RestoreForUninstall(string sid, bool interactive)
    {
        int code = IndependentStartupTool.RestoreCurrentStartup();
        if (code == 0 || !interactive || StartupElevation.IsAdministrator() ||
            (!Directory.Exists(ProtectedStartupStore.Location) && !Directory.Exists(ProtectedStartupStore.LegacyLocation))) return code;
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, StartupElevation.ExecutableName))
        { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add("--authorized-restore");
        start.ArgumentList.Add(sid);
        try
        {
            using var process = System.Diagnostics.Process.Start(start);
            if (process == null) return 1;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return 1; }
    }
}
