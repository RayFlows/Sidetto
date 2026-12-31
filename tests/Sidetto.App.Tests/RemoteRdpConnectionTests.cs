// 文件职责：用模拟窗口验证远程连接的错误分类、凭据寿命、重入、超时与旧通知隔离。不连接网络。
using System.Runtime.InteropServices;
using System.Security;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

internal sealed class FakeRemoteRdpWindow : IRemoteRdpWindow
{
    public event Action<IRemoteRdpWindow, RdpPreviewNotice>? Notice;
    public event Action? CloseRequested;
    public bool AuthenticationWarning { get; init; }
    public bool? ClipboardEnabled { get; init; }
    internal Exception? ConnectError { get; init; }
    internal Action? OnDisconnect { get; set; }
    internal RemoteRdpProfile? Profile { get; private set; }
    internal SecureString? Submitted { get; private set; }
    internal int Disconnects { get; private set; }
    internal int Shown { get; private set; }
    internal bool Disposed { get; private set; }
    internal RemoteRdpStatus Status { get; private set; }

    /// <summary>保留实际交给窗口的只读引用，便于在断开后核实已被释放。</summary>
    public void Connect(RemoteRdpProfile profile, SecureString password)
    {
        Profile = profile;
        Submitted = password;
        if (ConnectError != null) throw ConnectError;
    }

    /// <summary>既可等待测试补发通知，也可在 Disconnect 返回前同步回调。</summary>
    public void Disconnect()
    {
        Disconnects++;
        OnDisconnect?.Invoke();
    }

    /// <summary>记录主动恢复窗口。</summary>
    public void ShowDesktop() => Shown++;

    /// <summary>记录窗口显示的文本。</summary>
    public void Present(RemoteRdpStatus status) => Status = status;

    /// <summary>模拟用户点击远程窗口的关闭键。</summary>
    internal void Close() => CloseRequested?.Invoke();

    /// <summary>按指定顺序发送原始通知。</summary>
    internal void Report(RdpPreviewEvent kind, int code = 0, int extended = 0) => Notice?.Invoke(this, new(kind, code, extended));

    /// <summary>模拟已进入队列的断开回调，即使事件解除订阅，原委托也仍会到达。</summary>
    internal Action DelayedDisconnect()
    {
        var queued = Notice;
        return () => queued?.Invoke(this, new(RdpPreviewEvent.Disconnected, 516));
    }

    /// <summary>标记窗口释放。</summary>
    public void Dispose() => Disposed = true;
}

[TestClass]
public sealed class RemoteRdpConnectionTests
{
    private static readonly RemoteRdpProfile Profile = new("pc.example.test", 33489, "fixture", "ORG", true, false);

    /// <summary>仅为测试提供内存中的占位符，返回时释放调用方的密码。</summary>
    private static void Start(RemoteRdpConnection connection)
    {
        using var secret = new SecureString();
        secret.AppendChar('x');
        secret.MakeReadOnly();
        connection.Connect(Profile, secret);
    }

    /// <summary>重连等待原生确认，不复用旧窗口。即使旧回调已经排队，也不能关闭新的连接。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReconnectWaitsForDisconnectAndKeepsOnlyTheSameIdentity(bool synchronous)
    {
        FakeRemoteRdpWindow first = new(), second = new();
        var windows = new Queue<FakeRemoteRdpWindow>([first, second]);
        using var connection = new RemoteRdpConnection(windows.Dequeue);
        Start(connection);
        Start(connection);
        Assert.AreEqual(RemoteRdpState.Connecting, connection.State);
        Assert.IsTrue(first.Submitted!.IsReadOnly());
        first.Report(RdpPreviewEvent.Connected);
        Assert.AreEqual(RemoteRdpState.SigningIn, connection.State);
        Assert.IsFalse(connection.CanReconnect);
        first.Report(RdpPreviewEvent.LoginComplete);
        Assert.IsTrue(connection.CanReconnect);
        Action late = first.DelayedDisconnect();
        if (synchronous) first.OnDisconnect = () => first.Report(RdpPreviewEvent.Disconnected, 1);
        connection.Reconnect(false, true);
        connection.Reconnect(true, false);
        if (!synchronous)
        {
            Assert.AreEqual(RemoteRdpState.Disconnecting, connection.State);
            Assert.IsNull(second.Profile);
            first.Report(RdpPreviewEvent.LoginComplete);
            Assert.AreEqual(RemoteRdpState.Disconnecting, connection.State);
            first.Report(RdpPreviewEvent.Disconnected, 1);
        }
        Assert.AreEqual(1, first.Disconnects);
        Assert.IsTrue(first.Disposed);
        Assert.AreEqual(Profile.Server, second.Profile!.Server);
        Assert.AreEqual(Profile.Port, second.Profile.Port);
        Assert.AreEqual(Profile.UserName, second.Profile.UserName);
        Assert.AreEqual(Profile.Domain, second.Profile.Domain);
        Assert.IsTrue(second.Profile.RelativeMouseMode && !second.Profile.ShareClipboard);
        Assert.AreEqual(1, second.Submitted!.Length);
        second.Report(RdpPreviewEvent.LoginComplete);
        late();
        Assert.AreEqual(RemoteRdpState.Connected, connection.State);
        Assert.IsFalse(second.Disposed);
        StringAssert.Contains(connection.Status.Message, UiText.RemoteRdpClipboardOff);
        second.Close();
        connection.Disconnect();
        Assert.AreEqual(1, second.Disconnects);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = second.Submitted.Length);
        second.Report(RdpPreviewEvent.Disconnected, 1);
        Assert.IsTrue(second.Disposed);
        Assert.AreEqual(RemoteRdpState.Idle, connection.State);
        Assert.IsFalse(connection.Status.Error);
    }

    /// <summary>密码拒绝后清除原密码，允许在 Windows 界面纠正。随后的无关中断不应沿用旧提示。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LogonFailureSurvivesGenericDisconnectUntilLoginSucceeds(bool recovered)
    {
        var window = new FakeRemoteRdpWindow();
        using var connection = new RemoteRdpConnection(() => window);
        Start(connection);
        window.Report(RdpPreviewEvent.Connected);
        window.Report(RdpPreviewEvent.LogonNotice, -2);
        Assert.IsFalse(connection.Status.Error);
        Assert.AreEqual(1, window.Submitted!.Length);
        window.Report(RdpPreviewEvent.LogonNotice, 0);
        Assert.IsTrue(window.Status.Error);
        StringAssert.Contains(window.Status.Message, UiText.RemoteRdpCredentials);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = window.Submitted.Length);
        if (recovered)
        {
            window.Report(RdpPreviewEvent.LoginComplete);
            Assert.IsFalse(connection.CanReconnect);
            Assert.IsFalse(connection.Status.Error);
        }
        window.Report(RdpPreviewEvent.Disconnected, recovered ? 2308 : 4);
        Assert.IsTrue(connection.Status.Error);
        StringAssert.Contains(connection.Status.Message, recovered ? UiText.RemoteRdpNetwork : UiText.RemoteRdpCredentials);
        Assert.IsTrue(window.Disposed);
    }

    /// <summary>关闭、超时、原生拒绝或页面释放时不得向其他目标重试，也不把异常中的身份写入提示。</summary>
    [STATestMethod]
    [DataRow("cancel")]
    [DataRow("timeout")]
    [DataRow("throw")]
    [DataRow("dispose")]
    public void AbandonedReconnectReleasesPasswordAndNeverRestarts(string outcome)
    {
        var first = new FakeRemoteRdpWindow();
        int created = 0;
        using var connection = new RemoteRdpConnection(() => { created++; return first; });
        Start(connection);
        first.Report(RdpPreviewEvent.LoginComplete);
        if (outcome == "throw") first.OnDisconnect = () => throw new COMException("sensitive-marker");
        connection.Reconnect(false, true);
        switch (outcome)
        {
            case "cancel":
                first.Close();
                first.Report(RdpPreviewEvent.Disconnected, 1);
                break;
            case "timeout":
                connection.DisconnectTimedOut();
                break;
            case "dispose":
                connection.Dispose();
                break;
        }
        Assert.AreEqual(1, created);
        Assert.AreEqual(RemoteRdpState.Idle, connection.State);
        Assert.IsTrue(first.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = first.Submitted!.Length);
        Assert.AreEqual(outcome is "throw" or "timeout", connection.Status.Error);
        Assert.IsFalse(connection.Status.Message.Contains("sensitive-marker", StringComparison.Ordinal));
    }

    /// <summary>等待断开时遇到登录拒绝、网络故障或控件终止，不能继续重试同一个密码。</summary>
    [STATestMethod]
    [DataRow(RdpPreviewEvent.Disconnected, 2055, 0)]
    [DataRow(RdpPreviewEvent.Disconnected, 1, 768)]
    [DataRow(RdpPreviewEvent.Disconnected, 516, 0)]
    [DataRow(RdpPreviewEvent.LogonNotice, 0, 0)]
    [DataRow(RdpPreviewEvent.FatalError, 100, 0)]
    public void ReconnectStopsOnFailure(RdpPreviewEvent kind, int code, int extended)
    {
        var window = new FakeRemoteRdpWindow();
        int attempts = 0;
        using var connection = new RemoteRdpConnection(() => { attempts++; return window; });
        Start(connection);
        window.Report(RdpPreviewEvent.LoginComplete);
        connection.Reconnect(true, true);
        window.Report(kind, code, extended);
        if (kind == RdpPreviewEvent.LogonNotice) window.Report(RdpPreviewEvent.Disconnected, 1);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(RemoteRdpState.Idle, connection.State);
        Assert.IsTrue(window.Disposed && connection.Status.Error);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = window.Submitted!.Length);
    }

    /// <summary>窗口在断开回调后又抛出异常时，不能销毁刚开始的重连。</summary>
    [STATestMethod]
    public void ExceptionFromPreviousWindowDoesNotTearDownReconnect()
    {
        FakeRemoteRdpWindow old = new(), current = new();
        var windows = new Queue<FakeRemoteRdpWindow>([old, current]);
        using var connection = new RemoteRdpConnection(windows.Dequeue);
        Start(connection);
        old.Report(RdpPreviewEvent.LoginComplete);
        old.OnDisconnect = () =>
        {
            old.Report(RdpPreviewEvent.Disconnected, 1);
            throw new COMException();
        };
        connection.Reconnect(false, true);
        Assert.AreEqual(RemoteRdpState.Connecting, connection.State);
        Assert.IsFalse(current.Disposed);
        Assert.AreEqual(1, current.Submitted!.Length);
    }

    /// <summary>发布连接状态时被取消或退出，无需等待尚未发生的网络操作。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CancellingBeforeSubmissionDoesNotSendPassword(bool dispose)
    {
        var window = new FakeRemoteRdpWindow();
        using var connection = new RemoteRdpConnection(() => window);
        connection.Changed += () =>
        {
            if (connection.State != RemoteRdpState.Connecting) return;
            if (dispose) connection.Dispose();
            else connection.Disconnect();
        };
        Start(connection);
        Assert.IsNull(window.Submitted);
        Assert.IsTrue(window.Disposed);
        Assert.AreEqual(RemoteRdpState.Idle, connection.State);
    }

    /// <summary>只根据异常类型识别输入选项失败，模拟原生异常中的敏感内容不会出现在页面中。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InputFailuresExplainTheRejectedOption(bool clipboard)
    {
        var failure = new RemoteRdpInputException(clipboard, new COMException("sensitive-marker"));
        var status = RemoteRdpStatus.ControlFailure(failure);
        StringAssert.Contains(status.Message, clipboard ? UiText.RemoteRdpClipboardRejected : UiText.RemoteRdpMouseRejected);
        Assert.IsFalse(status.Message.Contains("sensitive-marker", StringComparison.Ordinal));
    }

    /// <summary>同步配置错误只返回 HRESULT 和固定说明，不保留原始异常中的输入。</summary>
    [STATestMethod]
    public void NativeExceptionDoesNotExposeCredentials()
    {
        var window = new FakeRemoteRdpWindow { ConnectError = new COMException("sensitive-marker", unchecked((int)0x800B010F)) };
        using var connection = new RemoteRdpConnection(() => window);
        Start(connection);
        Assert.AreEqual(RemoteRdpState.Idle, connection.State);
        Assert.IsTrue(window.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = window.Submitted!.Length);
        StringAssert.Contains(connection.Status.Message, UiText.RemoteRdpCertificate);
        StringAssert.Contains(connection.Status.Message, "0x800B010F");
        Assert.IsFalse(connection.Status.Message.Contains("sensitive-marker", StringComparison.Ordinal));
    }

    /// <summary>校验系统通过 COM 直接报告的身份验证及网络错误，保留便于查询的十六进制代码。</summary>
    [TestMethod]
    [DataRow(unchecked((int)0x8007052E), nameof(UiText.RemoteRdpCredentials))]
    [DataRow(unchecked((int)0x8009030C), nameof(UiText.RemoteRdpCredentials))]
    [DataRow(unchecked((int)0x8009035E), nameof(UiText.RemoteRdpNla))]
    [DataRow(unchecked((int)0x8009035F), nameof(UiText.RemoteRdpNla))]
    [DataRow(unchecked((int)0x80090325), nameof(UiText.RemoteRdpCertificate))]
    [DataRow(unchecked((int)0x8007274D), nameof(UiText.RemoteRdpNetwork))]
    public void SecurityAndNetworkErrorsKeepHResult(int code, string key)
    {
        var status = RemoteRdpStatus.ControlFailure(new COMException("sensitive-marker", code));
        StringAssert.Contains(status.Message, UiText.ResourceManager.GetString(key)!);
        StringAssert.Contains(status.Message, $"0x{code:X8}");
        Assert.IsFalse(status.Message.Contains("sensitive-marker", StringComparison.Ordinal));
    }

    /// <summary>分别覆盖断开原因、扩展原因、证书警告以及系统直接交付的错误码。</summary>
    [TestMethod]
    [DataRow(260, 0, false, nameof(UiText.RemoteRdpNetwork))]
    [DataRow(516, 0, false, nameof(UiText.RemoteRdpNetwork))]
    [DataRow(2055, 0, false, nameof(UiText.RemoteRdpCredentials))]
    [DataRow(50331669, 0, false, nameof(UiText.RemoteRdpCredentials))]
    [DataRow(4, 768, false, nameof(UiText.RemoteRdpCredentials))]
    [DataRow(2825, 0, false, nameof(UiText.RemoteRdpNla))]
    [DataRow(5639, 0, false, nameof(UiText.RemoteRdpNla))]
    [DataRow(1798, 0, false, nameof(UiText.RemoteRdpCertificate))]
    [DataRow(2311, 0, false, nameof(UiText.RemoteRdpCertificate))]
    [DataRow(6919, 0, false, nameof(UiText.RemoteRdpCertificate))]
    [DataRow(1, 0, true, nameof(UiText.RemoteRdpWarning))]
    [DataRow(9876, 0, false, nameof(UiText.RemoteRdpFailure))]
    public void DisconnectReportsTheRightCause(int code, int extended, bool warning, string key)
    {
        var status = RemoteRdpStatus.Ended(new(RdpPreviewEvent.Disconnected, code, extended), null, warning);
        Assert.IsTrue(status.Error);
        StringAssert.Contains(status.Message, UiText.ResourceManager.GetString(key)!);
        StringAssert.Contains(status.Message, code.ToString());
        if (extended != 0) StringAssert.Contains(status.Message, extended.ToString());
    }

    /// <summary>客户端请求开启和明确关闭的提示不同，不能将属性读回说成双向传输成功。</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(true)]
    [DataRow(false)]
    public void ClipboardStatusReflectsPolicyUncertainty(bool? readback)
    {
        var status = RemoteRdpStatus.SignedIn(Profile, readback);
        StringAssert.Contains(status.Message, readback == false ? UiText.RemoteRdpClipboardBlocked : UiText.RemoteRdpClipboardRequested);
    }
}
