/*
 * 文件职责：将随应用安装的独立更新器复制出安装目录，以一次性双向管道完成两阶段交接。
 * 安全约束：先确认本程序就是已登记的安装副本，再等待更新器复核成功；释放未提交的管道即取消。
 */
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sidetto.App;

/// <summary>修复时同时复核执行交接的程序和将要重新安装的整个版本。</summary>
internal sealed record RepairTicket(string HostHash, byte[] SignedManifest);

internal sealed class UpdateHandoff : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamWriter _commands;

    /// <summary>持有已准备的子进程及其输入管道，直到原窗口确认关闭或放弃更新。</summary>
    private UpdateHandoff(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _commands = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
    }

    /// <summary>核对安装登记和工作进程的启动回执。开发目录和便携副本不可静默覆盖已安装应用。</summary>
    internal static async Task<UpdateHandoff> PrepareAsync(VerifiedUpdate package, CancellationToken cancel)
    {
        using var entry = DesktopRestart.OpenInstallation(DesktopRestart.UninstallKey);
        return await PrepareAtPathAsync(package, entry?.GetValue("InstallLocation") as string, cancel);
    }

    /// <summary>仅从已登记目录复制随包的更新器。隔离验收使用随机安装记录，不读取或覆盖真实安装。</summary>
    internal static async Task<UpdateHandoff> PrepareAtPathAsync(VerifiedUpdate package, string? location,
        CancellationToken cancel, RepairTicket? repair = null, string registration = DesktopRestart.UninstallKey)
    {
        string? host = Environment.ProcessPath;
        bool standalone = repair != null && Path.GetFileName(host) == "Sidetto.Updater.exe";
        bool registered = standalone ? DesktopRestart.IsInstalledDirectory(location, Path.GetDirectoryName(host))
            : DesktopRestart.IsInstalledApp(location, host);
        if (!registered || location == null || host == null)
            throw new InvalidOperationException(UiText.UpdateLocation);
        await Task.Run(() =>
        {
            var installed = UpdateInstallation.Read(registration);
            if (!DesktopRestart.IsInstalledDirectory(installed.Directory, location))
                throw new InvalidOperationException(UiText.UpdateLocation);
            UpdateFileUse.EnsureAvailable(location);
        }, cancel);
        string directory = Path.GetDirectoryName(package.FilePath)!;
        string workerPath = Path.Combine(directory, "Sidetto.Updater.exe");
        // 修复时另一份程序可能已经损坏。用本次入口的副本交接，并锁住已核对的副本直到工作进程启动。
        await CopyWorkerAsync(workerPath, repair == null ? Path.Combine(AppContext.BaseDirectory, "Sidetto.Updater.exe") : host, cancel);
        using var copy = repair == null ? null : File.OpenRead(workerPath);
        if (copy != null && Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(copy, cancel)) != repair!.HostHash)
            throw new InvalidDataException(standalone ? UiText.RepairDamaged :
                UiText.AppDamaged);
        string name = $"Sidetto.{(repair == null ? "Update" : "Repair")}.{Guid.NewGuid():N}";
        using var worker = PersonalUpdateProcess.Start(workerPath, name, registration);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        // 更新器只需要验证连接者的 PID，不能借管道模拟管理员窗口。
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int peer) || peer != worker.Id || worker.HasExited)
                throw new IOException(UiText.UpdaterVerification);
            var ticket = new UpdateHandoff(pipe);
            // 普通更新器可能无权自行打开管理员进程。只交给它查询映像路径及等待退出所需的句柄。
            using var current = Process.GetCurrentProcess();
            if (!DuplicateHandle(current.SafeHandle, current.SafeHandle, worker.SafeHandle, out nint parent,
                0x00100000 | 0x1000, false, 0)) throw new IOException(UiText.ExitSignalError);
            ticket._commands.WriteLine(parent.ToInt64().ToString(CultureInfo.InvariantCulture));
            ticket._commands.WriteLine(Path.GetFileName(package.FilePath));
            ticket._commands.WriteLine(package.Hash);
            if (repair != null) await ticket._commands.WriteLineAsync(Convert.ToBase64String(repair.SignedManifest).AsMemory(), timeout.Token);
            using var reply = new StreamReader(pipe, leaveOpen: true);
            if (await reply.ReadLineAsync(timeout.Token) != "READY")
                throw new IOException(UiText.HandoffError);
            return ticket;
        }
        catch { pipe.Dispose(); throw; }
    }

    /// <summary>
    /// 取消上一次安装会关闭管道，独立更新器随后退出。立即重试时 Windows 可能还占用缓存中的副本。
    /// 只对共享冲突和 Windows 尚未释放的文件映射等待至多四秒，保留取消请求和其他文件错误。
    /// </summary>
    private static async Task CopyWorkerAsync(string workerPath, string original, CancellationToken cancel)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int userMappedFile = unchecked((int)0x800704C8);
        for (int retry = 0; ; retry++)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                StartupUserAccess.AsUser(() =>
                {
                    File.Copy(original, workerPath, true);
                    return true;
                });
                return;
            }
            catch (IOException ex) when ((ex.HResult == sharingViolation || ex.HResult == userMappedFile) && retry < 40)
            {
                await Task.Delay(100, cancel);
            }
        }
    }

    /// <summary>仅在主窗口确实完成关闭时授权写入；工作进程还会等待原进程退出。</summary>
    internal void Commit() => _commands.WriteLine("INSTALL");

    /// <summary>关闭管道使未获授权的更新器自行结束。工作进程已获授权时则与主程序独立运行。</summary>
    public void Dispose()
    {
        try { _commands.Dispose(); }
        finally { _pipe.Dispose(); }
    }

    /// <summary>从内核查询管道服务端的进程标识，仅接受本次实际启动的更新器。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int process);

    /// <summary>在本次更新器的句柄表中创建限定访问权的引用，交给工作进程在结束时释放。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(SafeProcessHandle sourceProcess, SafeProcessHandle source,
        SafeProcessHandle destinationProcess, out nint destination, uint access, bool inherit, uint options);
}
