/*
 * 文件职责：从缓存目录运行，在校验安装包、取得原进程句柄并收到明确授权后，等待主程序退出。
 * 安装边界：普通权限交接，安装包自行申请全机安装授权；不终止进程，不操作 RDP、凭据或 Windows 服务。
 * 失败处理：交接前的错误经管道显示在原窗口，交接后的错误由更新器显示，安装失败不启动新版。
 */
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Sidetto.App;

namespace Sidetto.Updater;

internal static class InstallWorker
{
    /// <summary>与原窗口握手。原窗口崩溃、取消或关闭管道而没有提交 INSTALL，都不允许写入安装目录。</summary>
    internal static int Run(string[] args)
    {
        bool committed = false;
        bool installed = false;
        bool repair = false;
        try
        {
            string registration = DesktopRestart.UninstallKey;
            if (args is [_, _, _, var installationId] && Guid.TryParseExact(installationId, "D", out var guid))
            {
                registration = $"{DesktopRestart.UninstallRoot}{guid:B}_is1";
                args = args[..3];
            }
            // 旧版交接只传两个参数。新版从发起更新或修复的窗口取得本次显示语言。
            if (args is [_, _, DisplayLanguage.English or DisplayLanguage.Chinese])
            {
                DisplayLanguage.Apply(args[2]);
                args = args[..2];
            }
            if (args is not [var pid, var pipeName] || !int.TryParse(pid, CultureInfo.InvariantCulture, out int id) ||
                !Regex.IsMatch(pipeName, @"\A(?:(?:Sidetto|SideStage)\.Update|Sidetto\.Repair)\.[0-9a-f]{32}\z")) return 2;
            repair = pipeName.StartsWith("Sidetto.Repair.", StringComparison.Ordinal);
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int client) || client != id) return 2;
            using var input = new StreamReader(pipe, leaveOpen: true);
            using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            if (!long.TryParse(input.ReadLine(), CultureInfo.InvariantCulture, out long handle) || handle <= 0) return 2;
            using var parent = new SafeProcessHandle((nint)handle, true);
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            if (GetProcessId(parent) != id || !QueryFullProcessImageName(parent, 0, path, ref size))
                throw new IOException(UiText.UnknownOriginal);
            string app = path.ToString();
            string host = Path.GetFileName(app);
            string alternate = repair ? "Sidetto.Updater.exe" : "SideStage.exe";
            if (!host.Equals("Sidetto.exe", StringComparison.OrdinalIgnoreCase) &&
                !host.Equals(alternate, StringComparison.OrdinalIgnoreCase))
                throw new IOException(UiText.UpdateRequester);
            string name = input.ReadLine() ?? "", hash = input.ReadLine() ?? "";
            if (!Regex.IsMatch(name, @"\A(?:SideStage|Sidetto)-[0-9]+\.[0-9]+\.[0-9]+(?:-(?:alpha|beta|rc)\.[0-9]+)?-Setup-x64\.exe\z") ||
                !Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z")) return 2;
            string directory = Path.GetDirectoryName(Environment.ProcessPath!)!;
            string installer = Path.Combine(directory, name);
            string appDirectory = Path.GetDirectoryName(app)!;
            var before = UpdateInstallation.Read(registration);
            if (!DesktopRestart.IsInstalledDirectory(before.Directory, appDirectory))
                throw new IOException(UiText.UpdateLocation);
            InstallManifest? manifest = null;
            if (repair)
            {
                var build = ReleaseUpdateFeed.FromBuild();
                if (build.ProjectFeed == null || input.ReadLine() is not { Length: > 0 and <= 175000 } proof) return 2;
                manifest = build.ProjectFeed.VerifyManifest(Convert.FromBase64String(proof), build.Current);
                if (name != manifest.Installer || hash != manifest.Sha256) return 2;
            }
            // 将只读文件锁保持到安装结束，避免验证和执行之间有其他写入。
            using var file = File.OpenRead(installer);
            if ((manifest != null && file.Length != manifest.Size) || Convert.ToHexStringLower(SHA256.HashData(file)) != hash)
                throw new IOException(UiText.DownloadAgain);
            output.WriteLine("READY");
            if (input.ReadLine() != "INSTALL") return 2;
            committed = true;
            if (WaitForSingleObject(parent, 30000) != 0) throw new IOException(UiText.AppStillOpen);
            if (UpdateInstallation.Read(registration) != before) throw new IOException(UiText.UpdateLocation);
            // 用户可能在检查后更换过文件，写入之前再确认目录里没有链接。
            if (manifest != null)
                InstallationRepair.InspectAsync(appDirectory, manifest, CancellationToken.None).GetAwaiter().GetResult();
            string log = Path.Combine(directory, "install.log");
            var start = new ProcessStartInfo(installer) { UseShellExecute = false, WorkingDirectory = directory };
            bool sidetto = name.StartsWith("Sidetto-", StringComparison.Ordinal);
            string updateArgument = sidetto ? "/SIDETTOUPDATE=1" : "/SIDESTAGEUPDATE=1";
            // 已在主窗口确认安装：跳过向导选择页，只显示真实的文件安装进度，不再弹出第二次确认。
            foreach (string arg in new[] { "/SILENT", "/NOCANCEL", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCLOSEAPPLICATIONS",
                "/SP-", updateArgument, $"/DIR={appDirectory}", $"/LOG={log}" }) start.ArgumentList.Add(arg);
            start.ArgumentList.Add("/SIDETTOREGISTEREDRESTART=1");
            start.ArgumentList.Add(DisplayLanguage.IsEnglish ? "/LANG=en" : "/LANG=zhcn");
            if (repair) start.ArgumentList.Add("/SIDETTOREPAIR=1");
            using var setup = Process.Start(start) ?? throw new IOException(UiText.InstallerFailed);
            setup.WaitForExit();
            if (setup.ExitCode != 0) throw new IOException(string.Format(UiText.InstallerExit, setup.ExitCode, log));
            string entryName = sidetto ? "Sidetto.exe" : "SideStage.exe";
            string requested = name[(name.IndexOf('-') + 1)..^"-Setup-x64.exe".Length];
            appDirectory = before.RestartDirectory(UpdateInstallation.Read(registration), requested, entryName);
            if (manifest != null && InstallationRepair.InspectAsync(appDirectory, manifest, CancellationToken.None)
                .GetAwaiter().GetResult().Length != 0)
                throw new IOException(UiText.RepairMismatch);
            installed = true;
            // 安装包名已经过签名清单和摘要复核。按对应的固定入口重启，避免打开目录中残留的旧版。
            string target = Path.Combine(appDirectory, entryName);
            using var restarted = Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = appDirectory })
                ?? throw new IOException(UiText.LaunchRejected);
            return 0;
        }
        catch (Exception ex)
        {
            if (installed)
            {
                // 原窗口已经退出，将启动失败原因保存在本次更新目录，方便从安装日志旁找到。
                try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "restart-error.log"), ex.Message); }
                catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
                MessageBox(0, string.Format(UiText.RestartManually, ex.Message), UiText.RestartFailed, 0x30);
            }
            else if (committed) MessageBox(0, ex.Message, repair ? UiText.RepairFailed : UiText.UpdateFailed, 0x10);
            return 1;
        }
    }

    /// <summary>核对收到的受限句柄属于正在与更新器通信的主程序。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetProcessId(SafeProcessHandle process);

    /// <summary>用有限查询权限读取可执行文件路径，不读取主窗口的进程内存。</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int count);

    /// <summary>核对请求者就是已打开句柄的主窗口进程。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    /// <summary>等待主程序释放安装目录中的文件后才开始安装。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    /// <summary>主窗口已退出时，使用系统错误提示展示可恢复的安装错误；不依赖正在替换的桌面运行库。</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string title, uint flags);
}
