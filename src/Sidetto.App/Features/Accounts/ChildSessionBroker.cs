/*
 * 文件职责：为助手和启动项提供只读会话判定。调用方不能指定目标、进程或会话号，
 * 服务端只根据 Windows 管道句柄核对会话，返回一个字节。身份或归属不明时不授予任何能力。
 */
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Sidetto.App;

internal sealed class ChildSessionBroker : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private int _closing;

    /// <summary>默认只接受本账户；独立通道额外允许指定 SID 查询一次判定结果。</summary>
    internal ChildSessionBroker(string name, Func<uint?> currentChild, SecurityIdentifier? reader = null)
        : this(token => ServeAsync(name, currentChild, token, reader)) { }

    /// <summary>让等待和收尾共用一次取消通知；可使用隔离的服务循环验证退出时序。</summary>
    internal ChildSessionBroker(Func<CancellationToken, Task> serve)
    {
        _worker = serve(_lifetime.Token);
    }

    /// <summary>只接受由本机 WTS 从当前父桌面返回的有效会话号。</summary>
    internal static uint? QueryChild() => WTSGetChildSessionId(out var id) && id != uint.MaxValue ? id : null;

    /// <summary>每次连接重新查询当前子会话。无法确定或 Windows 拒绝查询时返回放行决定。</summary>
    private static async Task ServeAsync(string name, Func<uint?> currentChild, CancellationToken stop, SecurityIdentifier? reader)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = CreateDecisionPipe(name, reader);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                bool child = GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var actual) && actual == currentChild();
                stop.ThrowIfCancellationRequested();
                await pipe.WriteAsync(new byte[] { child ? (byte)1 : (byte)0 }, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100, stop).ConfigureAwait(false);
            }
        }
    }

    /// <summary>以实际登录用户的 SID 创建只发送判定结果的本机管道，让同一账户的普通启动代理也能读取管理员窗口的结果。</summary>
    private static NamedPipeServerStream CreateDecisionPipe(string name, SecurityIdentifier? reader)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException(UiText.StartupOwner);
        var security = new PipeSecurity();
        // 提权令牌的默认所有者可能是管理员组。显式指定账户，并拒绝网络登录访问本机判定。
        string readOnly = reader == null || reader == user ? "" : $"(A;;GR;;;{reader.Value})";
        security.SetSecurityDescriptorSddlForm($"D:P(D;;GA;;;NU)(A;;GA;;;{user.Value}){readOnly}");
        security.SetOwner(user);
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.Out, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    /// <summary>立即撤销本次授权，不在窗口线程等待正在进行的 Windows 归属查询。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0) _ = FinishAsync();
    }

    /// <summary>先停止接收连接，再等正在使用令牌的服务退出，最后释放句柄。</summary>
    private async Task FinishAsync()
    {
        try { await Task.WhenAll(_lifetime.CancelAsync(), _worker).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.Security.SecurityException or System.ComponentModel.Win32Exception) { /* 已关闭的通道不再提供判定。 */ }
        finally { _lifetime.Dispose(); }
    }

    /// <summary>取发起当前连接的真实会话编号。</summary>
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);

    /// <summary>在主桌面查询 Windows 分配给当前父会话的子会话编号。</summary>
    [DllImport("wtsapi32.dll")] private static extern bool WTSGetChildSessionId(out uint session);
}
