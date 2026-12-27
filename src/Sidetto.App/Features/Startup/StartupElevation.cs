/*
 * 文件名称：StartupElevation.cs
 * 文件职责：在普通启动器与经 UAC 授权的主窗口之间分派启动请求。
 * 交接约定：管理员进程确认账户并接管主窗口后，普通启动器即可退出。
 */
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace Sidetto.App;

internal enum StartupRoute { Home, Exit, DifferentAccount }

internal static class StartupElevation
{
    internal const string SettingsKey = @"Software\Sidetto";
    internal const string LegacySettingsKey = @"Software\SideStage";
    internal const string ExecutableName = "Sidetto.exe";
    private const string AuthorizedArgument = "--authorized-window";
    private const string ReadyArgument = "--launch-ready=";
    internal const int DifferentAccountExitCode = 21842;

    /// <summary>只检查当前进程有效的管理员角色，能区分管理员账户的普通令牌与已授权令牌。</summary>
    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>主窗口必须取得原账户的管理员令牌。助手和维护命令均由入口提前分流。</summary>
    internal static StartupRoute Choose(string[] args, bool elevated, string sid, Func<bool, string, int> request)
    {
        if (args is [AuthorizedArgument, ..])
            return elevated && args is [_, var user, ..] && user == sid ? StartupRoute.Home : StartupRoute.DifferentAccount;
        // 旧快捷方式的 --standard 只保留启动兼容性，不再跳过授权。未知参数不能触发提权。
        if (args is not ([] or ["--classic"] or ["--standard"])) return StartupRoute.Exit;
        if (elevated) return StartupRoute.Home;
        request(args is ["--classic"], sid);
        return StartupRoute.Exit;
    }

    /// <summary>构造交给 Windows 的授权请求。升级后安装目录可能仍叫 SideStage，入口使用新版文件名。</summary>
    internal static ProcessStartInfo CreateRequest(bool classic, string sid, Guid id)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, ExecutableName))
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory,
        };
        info.ArgumentList.Add(AuthorizedArgument);
        info.ArgumentList.Add(sid);
        if (classic) info.ArgumentList.Add("--classic");
        info.ArgumentList.Add($"{ReadyArgument}{id:N}");
        return info;
    }

    /// <summary>为本次授权单独命名回执事件，只通知同一 Windows 会话里的启动器。</summary>
    internal static string ReadyName(Guid id) => $@"Local\Sidetto.LaunchReady.{id:N}";

    /// <summary>只在账户及管理员身份核对通过后，通知本次启动器。启动器提前退出时主窗口照常打开。</summary>
    internal static void ConfirmLaunch(string[] args)
    {
        if (args is not [AuthorizedArgument, _, .., var last] ||
            !last.StartsWith(ReadyArgument, StringComparison.Ordinal) ||
            !Guid.TryParseExact(last.AsSpan(ReadyArgument.Length), "N", out Guid id)) return;
        if (EventWaitHandle.TryOpenExisting(ReadyName(id), out var ready))
            using (ready) ready.Set();
    }

    /// <summary>换账户授权时子进程会先退出。就绪通知丢失时也给启动器的等待设上限。</summary>
    internal static int WaitForAcceptance(Process child, EventWaitHandle ready)
    {
        long deadline = Environment.TickCount64 + 30_000;
        while (Environment.TickCount64 < deadline)
        {
            if (ready.WaitOne(50)) return 0;
            if (child.HasExited) return child.ExitCode;
        }
        return 0;
    }

    /// <summary>通过 Windows 授权窗口启动同目录的固定宿主。取消或启动失败均不进入主窗口。</summary>
    internal static int Request(bool classic, string sid, Action<string> report)
    {
        Guid id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, ReadyName(id));
        var info = CreateRequest(classic, sid, id);
        Process? child;
        try { child = Process.Start(info); }
        catch (Win32Exception ex)
        {
            report(ex.NativeErrorCode == 1223
                ? UiText.ElevationCanceled
                : string.Format(UiText.ElevationStartError, ex.NativeErrorCode, ex.Message));
            return DifferentAccountExitCode;
        }
        if (child is null)
        {
            report(UiText.ElevationMissing);
            return DifferentAccountExitCode;
        }
        using (child)
        {
            int result = WaitForAcceptance(child, ready);
            if (result == DifferentAccountExitCode)
                report(UiText.ElevationWrongUser);
            return result;
        }
    }
}
