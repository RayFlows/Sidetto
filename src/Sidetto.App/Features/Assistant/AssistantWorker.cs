// 文件职责：子会话端核对主程序身份、取得窗口所有权，并在主桌面断开管道后收回助手。
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;
using Sidetto.SessionIdentity;
using Sidetto.Windows.Processes;

namespace Sidetto.App;

internal static class AssistantWorker
{
    /// <summary>手动入口只打开简版。完整助手必须先核对进程、会话和第一份状态，再请求简版让位。</summary>
    internal static int Run(string[] args)
    {
        try
        {
            if (args is [ChildAssistantEntry.LocalArgument]) return ChildAssistantEntry.Run();
            using var self = Process.GetCurrentProcess();
            if (args is [WindowsTaskSchedulerChildSessionProcessStarter.AssistantArgument, var name])
                return RunIndependent(name, self.SessionId);
            if (args is not [AssistantProtocol.Argument, var session, var owner, var id] ||
                !int.TryParse(session, out int child) || child <= 0 || child != self.SessionId ||
                !int.TryParse(owner, out int parent) || parent <= 0 || !Guid.TryParseExact(id, "N", out _)) return 1;
            using var pipe = new NamedPipeServerStream(AssistantProtocol.Prefix + id, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int peer) || peer != parent) return 1;
            return ShowAssistant(pipe, child, AssistantMode.Linked, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException
            or System.Security.SecurityException) { return 1; }
    }

    /// <summary>必须是同一主进程提供的归属判定和本机状态管道。独立助手不能以管理员身份运行。</summary>
    private static int RunIndependent(string name, int child)
    {
        const string prefix = WindowsTaskSchedulerChildSessionProcessStarter.AssistantPipePrefix;
        if (child <= 0 || StartupElevation.IsAdministrator() || !name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[prefix.Length..], "N", out _)) return 1;
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint host) || host == 0 ||
            !ChildSessionProof.IsIndependent(false, host)) return 1;
        return ShowAssistant(pipe, child, AssistantMode.Independent, timeout.Token);
    }

    /// <summary>自动与手动打开共享单实例。独立账户只唤回已打开的助手，不接管它，也不发送远控指令。</summary>
    private static int ShowAssistant(Stream pipe, int child, AssistantMode mode, CancellationToken stop)
    {
        using var reader = new StreamReader(pipe, leaveOpen: true);
        if (AssistantProtocol.ReadAsync(reader, stop).GetAwaiter().GetResult() is not { } initial) return 1;
        bool independent = mode == AssistantMode.Independent;
        using var single = AssistantHandoff.Acquire(ChildAssistantEntry.Show, stop, independent);
        if (single == null)
        {
            if (!independent) return 1;
            pipe.WriteByte(AssistantProtocol.Reused);
            return 0;
        }
        DisplayLanguage.Apply(initial.Language);
        ApplicationConfiguration.Initialize();
        using var window = new AssistantWindow(child, action =>
        {
            if (!independent) pipe.WriteByte((byte)action);
        }, mode, Environment.UserName);
        using var context = new ApplicationContext();
        window.FormClosed += (_, _) => context.ExitThread();
        window.ShownOnDesktop += () => pipe.WriteByte(AssistantProtocol.Shown);
        window.Start(initial);
        single.Listen(window.RequestOpen);
        window.BeginInvoke(() => _ = ReadStatusAsync(reader, window));
        Application.Run(context);
        return 0;
    }

    /// <summary>管道结束时直接回收助手，包括已经收进托盘的窗口。</summary>
    private static async Task ReadStatusAsync(StreamReader reader, AssistantWindow window)
    {
        try
        {
            while (await AssistantProtocol.ReadAsync(reader) is { } state && !window.IsDisposed)
                window.UpdateStatus(state);
        }
        catch (Exception ex) when (ex is IOException or JsonException or ObjectDisposedException) { }
        finally { if (!window.IsDisposed) window.ShutDown(); }
    }

    /// <summary>管道客户端必须是传入进程号的主程序。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int process);

    /// <summary>独立助手核对宿主身份时只采用内核返回的进程号。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);
}
