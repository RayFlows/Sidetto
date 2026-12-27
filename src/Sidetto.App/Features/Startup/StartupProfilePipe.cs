// 文件职责：一个启动项页面对应一个临时进程。两端互验身份，管道只传递有界的个人清单和本次开关编号。
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Sidetto.Input;
using Sidetto.SessionIdentity;
using Sidetto.Windows.Processes;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal interface IStartupProfile : IDisposable
{
    /// <summary>单个页面串行扫描和修改；失败不重试登录，不回退到主桌面清单。</summary>
    Task<StartupProfileReply> SendAsync(StartupProfileCommand request, CancellationToken cancellation);

    /// <summary>只读当前快照中的一张缩略图，不能指定文件路径或修改清单。</summary>
    Task<byte[]> IconAsync(int revision, int row, CancellationToken cancellation);
}

internal sealed class StartupProfilePipe : IStartupProfile
{
    internal const string Argument = "--startup-profile";
    private const string Prefix = "Sidetto.StartupProfile.";
    private const int MaxBytes = 2 * 1024 * 1024;
    private readonly StartupProfileAccess _target;
    private readonly NamedPipeServerStream _pipe;
    private readonly Process _worker;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private int _revision;
    private sealed record Handshake(long Handle, bool English);

    /// <summary>只保留进程及管道句柄，不保存凭据。</summary>
    private StartupProfilePipe(StartupProfileAccess target, NamedPipeServerStream pipe, Process worker) =>
        (_target, _pipe, _worker) = (target, pipe, worker);

    /// <summary>复用独立会话的单实例本机管道。身份、本次 PID、令牌权限和固定映像全部匹配才允许读取清单。</summary>
    internal static async Task<IStartupProfile> OpenAsync(StartupProfileAccess target,
        WindowsChildSessionCredentials credentials, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Guid id = Guid.NewGuid();
        var sid = new SecurityIdentifier(target.Account.Sid);
        var pipe = WindowsTaskSchedulerChildSessionProcessStarter.CreateSessionPipe(Prefix + id.ToString("N"), sid);
        Process? worker = null;
        try
        {
            worker = target.Start(id, credentials);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
            {
                var connected = pipe.WaitForConnectionAsync(waiting.Token);
                var exited = worker.WaitForExitAsync(waiting.Token);
                try
                {
                    if (await Task.WhenAny(connected, exited).ConfigureAwait(false) == exited)
                        throw new IOException(UiText.IndependentStartupRetry);
                    await connected.ConfigureAwait(false);
                }
                finally { await waiting.CancelAsync().ConfigureAwait(false); }
            }
            using var current = Process.GetCurrentProcess();
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) || pid != worker.Id ||
                worker.HasExited || worker.SessionId != current.SessionId ||
                MouseInputPermissions.ProcessIsElevated((uint)pid, expectedUser: sid) != false ||
                !string.Equals(WindowsProcessNativeMethods.TryGetImagePath(pid), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.OwnerMismatch);
            target.RequireCurrent();
            // 普通账户不能任意查询管理员进程。只交给本次工作进程一个用于核对映像和 PID 的只读句柄。
            if (!DuplicateHandle(current.SafeHandle, current.SafeHandle, worker.SafeHandle, out nint handle, 0x1000, false, 0))
                throw new IOException(UiText.IndependentStartupRetry);
            await WriteAsync(pipe, new Handshake(handle.ToInt64(), DisplayLanguage.IsEnglish), deadline.Token).ConfigureAwait(false);
            return new StartupProfilePipe(target, pipe, worker);
        }
        catch
        {
            pipe.Dispose();
            worker?.Dispose();
            throw;
        }
    }

    /// <summary>每次命令前重新核验主桌面和账户归属；超时即结束此次编辑，不能把迟到结果当作下次响应。</summary>
    public async Task<StartupProfileReply> SendAsync(StartupProfileCommand request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _target.RequireCurrent();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        await _exchange.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            await WriteAsync(_pipe, request, deadline.Token).ConfigureAwait(false);
            var result = await ReadAsync<StartupProfileReply>(_pipe, deadline.Token).ConfigureAwait(false);
            _revision = result.Revision;
            return result;
        }
        finally { _exchange.Release(); }
    }

    /// <summary>和开关共用串行通道，排队期间已刷新就跳过。超时不复用可能残留半帧的通道。</summary>
    public async Task<byte[]> IconAsync(int revision, int row, CancellationToken cancellation)
    {
        await _exchange.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (revision != _revision) return [];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            await WriteAsync(_pipe, new StartupProfileCommand(StartupProfileAction.Icon, revision, [row]), deadline.Token)
                .ConfigureAwait(false);
            return await ReadAsync<byte[]>(_pipe, deadline.Token, StartupIcon.Bytes * 4 / 3 + 2).ConfigureAwait(false);
        }
        catch (Exception error) when (Failed(error))
        {
            _pipe.Dispose();
            return [];
        }
        finally { _exchange.Release(); }
    }

    /// <summary>关页即结束通道。已经开始的一项由工具自行收尾，不强杀正在保存登记的进程。</summary>
    public void Dispose()
    {
        _pipe.Dispose();
        _worker.Dispose();
    }

    /// <summary>无界面入口，必须是本机全机安装版以及登记的普通账户。协议错误直接退出，不能落入正常启动或 UAC。</summary>
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is not [Argument, var value] || !Guid.TryParseExact(value, "N", out Guid id) || StartupElevation.IsAdministrator())
            return 1;
        try
        {
            // 安装目录及上级权限由管理员主程序检查；普通账户只读登记和实际映像。
            string? image = Environment.ProcessPath;
            using var identity = WindowsIdentity.GetCurrent();
            if (image == null || !IndependentSessionAgent.Installed() || identity.User == null || identity.IsSystem ||
                !GetProfileType(out uint type) || type != 0 ||
                !DesktopRestart.IsInstalledDirectory(StartupProfileAccess.Profile(identity.User),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                return 1;
            using var pipe = new NamedPipeClientStream(".", Prefix + id.ToString("N"), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value;
            if (owner == null || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int peer)) return 1;
            void RequireOwner()
            {
                using var key = Registry.LocalMachine.OpenSubKey(ChildSessionProof.Registration);
                if (key?.GetValue(owner) is not string[] pairs || !ChildSessionProof.Registered(owner, identity.User.Value, pairs))
                    throw new InvalidOperationException(UiText.OwnerMismatch);
            }
            RequireOwner();
            var hello = await ReadAsync<Handshake>(pipe, deadline.Token).ConfigureAwait(false);
            using var host = new SafeProcessHandle((nint)hello.Handle, true);
            var actualImage = new StringBuilder(32768);
            int length = actualImage.Capacity;
            if (host.IsInvalid || GetProcessId(host) != peer || !QueryFullProcessImageName(host, 0, actualImage, ref length) ||
                !image.Equals(actualImage.ToString(), StringComparison.OrdinalIgnoreCase)) return 1;
            DisplayLanguage.Apply(hello.English ? DisplayLanguage.English : DisplayLanguage.Chinese);
            var commands = StartupProfileCommands.ForCurrentUser(RequireOwner);
            while (true)
            {
                using var idle = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                var request = await ReadAsync<StartupProfileCommand>(pipe, idle.Token).ConfigureAwait(false);
                if (request.Action == StartupProfileAction.Icon)
                    await WriteAsync(pipe, commands.ReadIcon(request), idle.Token).ConfigureAwait(false);
                else
                    await WriteAsync(pipe, commands.Execute(request), idle.Token).ConfigureAwait(false);
            }
        }
        catch (EndOfStreamException) { return 0; }
        catch (Exception error) when (Failed(error)) { return 1; }
    }

    /// <summary>通信或核验失败后只接受用户主动重新加载。</summary>
    internal static bool Failed(Exception error) => StartupRuleBatch.Recoverable(error) ||
        error is InvalidOperationException or OperationCanceledException or JsonException or NotSupportedException;

    /// <summary>只接收长度受限的整条消息，避免在管理员窗口根据对端声明分配任意内存。</summary>
    internal static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellation, int limit = MaxBytes)
    {
        var size = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(size, cancellation).ConfigureAwait(false);
        int count = BitConverter.ToInt32(size);
        if (count is < 1 or > MaxBytes || count > limit) throw new InvalidDataException(UiText.IndependentStartupRetry);
        var data = new byte[count];
        await stream.ReadExactlyAsync(data, cancellation).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException(UiText.IndependentStartupRetry);
    }

    /// <summary>消息按长度分帧，不使用可无限增长的行缓冲区。</summary>
    internal static async Task WriteAsync<T>(Stream stream, T value, CancellationToken cancellation)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value);
        if (data.Length > MaxBytes) throw new InvalidDataException(UiText.IndependentStartupRetry);
        await stream.WriteAsync(BitConverter.GetBytes(data.Length), cancellation).ConfigureAwait(false);
        await stream.WriteAsync(data, cancellation).ConfigureAwait(false);
    }

    /// <summary>由 Windows 提供实际连接到本次管道的客户端 PID。</summary>
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    /// <summary>只接受本机常规配置。临时、漫游或强制配置均不作为可持续保存的个人启动项。</summary>
    [DllImport("userenv.dll")] private static extern bool GetProfileType(out uint type);
    /// <summary>核实服务端 PID。</summary>
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    /// <summary>向本次已核实的工具提供主进程的有限查询句柄。</summary>
    [DllImport("kernel32.dll")] private static extern bool DuplicateHandle(SafeProcessHandle sourceProcess,
        SafeProcessHandle source, SafeProcessHandle destination, out nint handle, uint access, bool inherit, uint options);
    /// <summary>由句柄查询主进程编号。</summary>
    [DllImport("kernel32.dll")] private static extern int GetProcessId(SafeProcessHandle handle);
    /// <summary>由只读句柄核对真实映像。</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
        SafeProcessHandle handle, uint flags, StringBuilder path, ref int length);
}
