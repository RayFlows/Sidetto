// 文件职责：把固定的助手或会话代理送到已验证的交互桌面。临时任务只活到握手结束。
using System.IO.Pipes;
using System.Security.Principal;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;
using Sidetto.Input;

namespace Sidetto.Windows.Processes;

internal sealed partial class WindowsTaskSchedulerChildSessionProcessStarter
{
    internal const string AssistantArgument = "--independent-assistant";
    internal const string AssistantExecutable = "Sidetto.Assistant.exe";
    internal const string AssistantPipePrefix = "Sidetto.Assistant.Independent.";

    /// <summary>独立助手不接受调用方提供的命令行、程序路径或远控请求。只向已确认身份的助手发送状态。</summary>
    internal static async Task<Stream> ConnectAssistantAsync(SessionId session, IndependentSessionTarget target,
        CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        int id = ConvertSessionId(session);
        string path = Path.Combine(AppContext.BaseDirectory, AssistantExecutable);
        Verify();
        if (!File.Exists(path)) throw new FileNotFoundException(UiText.AssistantLaunchFailed, path);
        string name = AssistantPipePrefix + Guid.NewGuid().ToString("N");
        var pipe = CreateSessionPipe(name, target.User);
        try
        {
            using var delivery = new TemporaryDelivery();
            delivery.Run(path, name, "", false, target.User, id, stop, assistant: true);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(AgentHandshakeTimeout);
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            VerifyPipeClient(pipe, path, id, false, target.User);
            Verify();
            timeout.Token.ThrowIfCancellationRequested();
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }

        void Verify()
        {
            using var host = WindowsIdentity.GetCurrent();
            target.RequireOwner(session, MouseInputPermissions.CurrentIsElevated(), host.User);
            WindowsChildSessionProcessLauncher.ValidateTargetChildSession(new WindowsSessionInspector(), session);
        }
    }

    private sealed class TemporaryDelivery : IDisposable
    {
        private readonly string _name = BuildTemporaryTaskName();
        private object? _service, _folder, _definition, _task;

        /// <summary>两类投递共用交互令牌、权限限定和指定会话的 RunEx，不保存账户密码。</summary>
        internal void Run(string path, string pipe, string token, bool elevatedMouse, SecurityIdentifier? user,
            int session, CancellationToken stop, bool shortcutOnly = false, bool assistant = false)
        {
            stop.ThrowIfCancellationRequested();
            bool protect = elevatedMouse || user != null;
            _service = ConnectToTaskScheduler();
            _folder = RequireComResult(InvokeComMethod(_service, "GetFolder", "\\"), "GetFolder");
            _definition = RequireComResult(InvokeComMethod(_service, "NewTask", 0), "NewTask");
            ConfigureTaskDefinition(_definition, path, pipe, token, elevatedMouse, user, shortcutOnly, assistant);
            stop.ThrowIfCancellationRequested();
            _task = RequireComResult(InvokeComMethod(_folder, "RegisterTaskDefinition", _name, _definition,
                protect ? TaskCreate | TaskDontAddPrincipalAce : TaskCreate, user?.Value, null!,
                TaskLogonInteractiveToken, protect ? "O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)" : null!),
                "RegisterTaskDefinition");
            stop.ThrowIfCancellationRequested();
            RunRegisteredTask(_task, session);
        }

        /// <summary>成功握手立即收回，异常时也只清理本次成功注册的任务。</summary>
        public void Dispose()
        {
            if (_task != null) DeleteTemporaryTask(_folder, _name);
            ReleaseComObject(_task);
            ReleaseComObject(_definition);
            ReleaseComObject(_folder);
            ReleaseComObject(_service);
            _task = _definition = _folder = _service = null;
        }
    }
}
