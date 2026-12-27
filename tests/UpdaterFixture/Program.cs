/*
 * 文件职责：代替真实 RDP 窗口，验证安装进程交接、取消与升级后重启。
 * 隔离约束：仅在带专用标记的验收安装目录内运行，不访问真实卸载项、用户凭据或远程会话。
 */
using System.Security.Principal;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Sidetto;
using Sidetto.App;

namespace Sidetto.App
{
    /// <summary>与生产交接接口一致的测试附件，哈希由隔离安装脚本计算。</summary>
    internal sealed record VerifiedUpdate(string FilePath, string Hash);
}

internal static class Program
{
    /// <summary>安装后复用主程序的权限选择入口，只有获选显示窗口的进程才能留下重启回执。</summary>
    private static async Task<int> Main(string[] args)
    {
        string dir = AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(dir, "fixture-only.txt"))) return 2;
        string? id = Directory.GetParent(Path.TrimEndingDirectorySeparator(dir))?.Name;
        if (!Guid.TryParseExact(id, "D", out _)) return 2;
        DisplayLanguage.Apply(DisplayLanguage.Read($@"Software\Sidetto.Tests\{id}"));
        // 隔离宿主不登记任何启动项；卸载器的恢复请求可以直接确认完成。
        if (args is ["--restore-startup-items", "--silent"]) return 0;
        if (args is ["--hold-installation"])
        {
            Console.WriteLine("READY");
            await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(45));
            return 0;
        }
        if (args.Length == 0 || args is ["--authorized-window", _, ..]) return CheckRestart(dir, args);
        if (args is [_, _, _, "--expect-elevated"])
        {
            if (!StartupElevation.IsAdministrator()) return 3;
            args = args[..3];
        }
        if (args is not [var action, var path, var hash]) return 2;
        string registration = $@"{DesktopRestart.UninstallRoot}{{{id}}}_is1";
        if (action == "busy") return await CheckBusyAsync(dir, new(path, hash), registration);
        if (action == "mapped") return await CheckMappedAsync(dir, new(path, hash), registration);
        if (action == "moved")
        {
            try { using var unexpected = await UpdateHandoff.PrepareAtPathAsync(new(path, hash), dir, CancellationToken.None, registration: registration); return 7; }
            catch (InvalidOperationException ex) when (ex.Message == UiText.UpdateLocation) { return 0; }
        }
        string next = Path.Combine(dir, "..", "next-language.txt");
        if (action == "install" && File.Exists(next) &&
            !DisplayLanguage.Save($@"Software\Sidetto.Tests\{id}", File.ReadAllText(next))) return 6;
        // 只在旧宿主的进程树设置标记。桌面正常启动的新版应取得桌面自己的环境。
        Environment.SetEnvironmentVariable("SIDETTO_FIXTURE_OLD_HOST", "1");
        // 在取消后重试的用例中主动保留短暂的只读锁，稳定复现上一个更新器尚未退出的情形。
        using var pending = action == "install" ? File.OpenRead(Path.Combine(Path.GetDirectoryName(path)!, "Sidetto.Updater.exe")) : null;
        var preparation = UpdateHandoff.PrepareAtPathAsync(new(path, hash), dir, CancellationToken.None, registration: registration);
        if (pending != null)
        {
            await Task.Delay(350);
            pending.Dispose();
        }
        using var ticket = await preparation;
        if (action == "install") ticket.Commit();
        return 0;
    }

    /// <summary>保留缓存文件的映射，主动确认 Windows 拒绝覆盖，再验证映射释放后能够重试交接。</summary>
    private static async Task<int> CheckMappedAsync(string dir, VerifiedUpdate update, string registration)
    {
        string cache = Path.Combine(Path.GetDirectoryName(update.FilePath)!, "Sidetto.Updater.exe");
        // 前一轮取消只负责关闭管道。等更新器真正释放映像，避免把它的共享冲突算成本轮映射结果。
        var deadline = Environment.TickCount64 + 10000;
        while (true)
        {
            try
            {
                using var probe = File.Open(cache, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020) && Environment.TickCount64 < deadline)
            {
                await Task.Delay(100);
            }
        }
        using var file = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var mapping = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        mapping.Dispose();
        file.Dispose();
        try { File.Copy(Path.Combine(dir, "Sidetto.Updater.exe"), cache, true); return 8; }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x800704C8)) { }
        var preparation = UpdateHandoff.PrepareAtPathAsync(update, dir, CancellationToken.None, registration: registration);
        await Task.Delay(1500);
        view.Dispose();
        using var ticket = await preparation;
        return 0;
    }

    /// <summary>打开同一份程序的另一个实例，检查交接在关闭当前宿主前被拒绝，并在占用解除后成功重试。</summary>
    private static async Task<int> CheckBusyAsync(string dir, VerifiedUpdate update, string registration)
    {
        using var other = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--hold-installation")
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            if (await other.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) != "READY") return 4;
            try { using var unexpected = await UpdateHandoff.PrepareAtPathAsync(update, dir, CancellationToken.None, registration: registration); return 5; }
            catch (IOException ex) when (ex.Message.Contains($"PID {other.Id}")) { }
        }
        finally
        {
            other.StandardInput.Close();
            await other.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        using var retry = await UpdateHandoff.PrepareAtPathAsync(update, dir, CancellationToken.None, registration: registration);
        return 0;
    }

    /// <summary>核对更新后新窗口的实际权限，取消时只登记取消，不创建普通窗口。</summary>
    private static int CheckRestart(string dir, string[] args)
    {
        string? runId = Directory.GetParent(Path.TrimEndingDirectorySeparator(dir))?.Name;
        if (!Guid.TryParseExact(runId, "D", out _)) return 2;
        string registration = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{runId}}}_is1";
        using var identity = WindowsIdentity.GetCurrent();
        if (args.Length == 0 && !StartupElevation.IsAdministrator() &&
            DesktopRestart.TryOpenPending(registration, Environment.ProcessPath!, identity)) return 0;
        // 用 v0.3.0 实际更新器验收时，旧宿主设置的是原来的变量名。
        if (Environment.GetEnvironmentVariable("SIDETTO_FIXTURE_OLD_HOST") == "1" ||
            Environment.GetEnvironmentVariable("SIDESTAGE_FIXTURE_OLD_HOST") == "1")
        {
            File.WriteAllText(Path.Combine(dir, "restarted.txt"), "inherited-updater-context");
            return 3;
        }
        bool elevated = StartupElevation.IsAdministrator();
        var route = StartupElevation.Choose(args, elevated, identity.User!.Value,
            (classic, sid) => StartupElevation.Request(classic, sid, message =>
            {
                File.WriteAllText(Path.Combine(dir, "authorization.txt"), message);
                if (message == UiText.ElevationCanceled) File.WriteAllText(Path.Combine(dir, "cancelled.txt"), "cancelled");
            }));
        if (route == StartupRoute.DifferentAccount) return StartupElevation.DifferentAccountExitCode;
        if (route == StartupRoute.Home)
        {
            StartupElevation.ConfirmLaunch(args);
            File.WriteAllText(Path.Combine(dir, "restarted-language.txt"), System.Globalization.CultureInfo.CurrentUICulture.Name);
            File.WriteAllText(Path.Combine(dir, "restarted-entry.txt"), Path.GetFileName(Environment.ProcessPath));
            File.WriteAllText(Path.Combine(dir, "restarted.txt"), elevated ? "administrator" : "standard");
        }
        return 0;
    }
}
