/*
 * 文件职责：管理一条出站远程桌面连接。所有操作在 UI 线程执行，每次连接有独立窗口和事件来源。
 * 重连只沿用当前目标的会话密码，收到旧连接的断开确认后才启动。终止、失败和退出均释放密码。
 */
using System.Security;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>远程窗口只提供本连接的操作。离屏测试通过相同接口模拟系统回调。</summary>
internal interface IRemoteRdpWindow : IDisposable
{
    event Action<IRemoteRdpWindow, RdpPreviewNotice>? Notice;
    event Action? CloseRequested;
    bool AuthenticationWarning { get; }
    bool? ClipboardEnabled { get; }
    /// <summary>提交当前目标及只在本次连接使用的凭据。</summary>
    void Connect(RemoteRdpProfile profile, SecureString password);
    /// <summary>请求原生控件断开，由事件确认结果。</summary>
    void Disconnect();
    /// <summary>恢复原有窗口并将焦点交给远程画面。</summary>
    void ShowDesktop();
    /// <summary>更新这个窗口的状态栏。</summary>
    void Present(RemoteRdpStatus status);
}

internal enum RemoteRdpState { Idle, Connecting, SigningIn, Connected, Disconnecting }

internal sealed class RemoteRdpConnection : IDisposable
{
    private readonly Func<IRemoteRdpWindow> _createWindow;
    private readonly System.Windows.Forms.Timer _closeTimer = new() { Interval = 5000 };
    private IRemoteRdpWindow? _window;
    private SecureString? _password;
    private RemoteRdpStatus? _logonFailure;
    private RemoteRdpProfile? _reconnect;
    private bool _disposed;

    internal event Action? Changed;
    internal RemoteRdpProfile? Profile { get; private set; }
    internal RemoteRdpState State { get; private set; }
    internal RemoteRdpStatus Status { get; private set; } = new("");
    internal bool CanReconnect => State == RemoteRdpState.Connected && _password != null;

    /// <summary>控件未确认断开时也允许用户收回窗口，但不能据此自动启动下一次连接。</summary>
    internal RemoteRdpConnection(Func<IRemoteRdpWindow> createWindow)
    {
        _createWindow = createWindow;
        _closeTimer.Tick += (_, _) => DisconnectTimedOut();
    }

    /// <summary>复制本次连接专用的密码。调用方在返回时即可清理输入框和自己的副本。</summary>
    internal void Connect(RemoteRdpProfile profile, SecureString password)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != RemoteRdpState.Idle) return;
        _password = password.Copy();
        _password.MakeReadOnly();
        Start(profile);
    }

    /// <summary>在原来的目标和账户上应用新的输入选项。连接中或断开中不叠加请求。</summary>
    internal void Reconnect(bool shareClipboard, bool relativeMouseMode)
    {
        if (!CanReconnect) return;
        _reconnect = Profile!.WithInput(shareClipboard, relativeMouseMode);
        BeginDisconnect();
    }

    /// <summary>更改目标或身份后，移除上一次尝试的提示和侧栏标记。</summary>
    internal void ClearStatus()
    {
        if (State == RemoteRdpState.Idle && Status.Message.Length != 0)
            Present(RemoteRdpState.Idle, new(""));
    }

    /// <summary>从首页恢复已最小化的远程画面，不重新登录。</summary>
    internal void ShowDesktop() => _window?.ShowDesktop();

    /// <summary>用户明确断开或关闭预览时，撤销待执行的重连并立即清理密码。</summary>
    internal void Disconnect()
    {
        _reconnect = null;
        ForgetPassword();
        BeginDisconnect();
    }

    /// <summary>每轮只使用新窗口，先绑定通知以接收控件在 Connect 内同步给出的结果。</summary>
    private void Start(RemoteRdpProfile profile)
    {
        Profile = profile;
        _logonFailure = null;
        IRemoteRdpWindow? window = null;
        try
        {
            _window = window = _createWindow();
            window.Notice += OnNotice;
            window.CloseRequested += Disconnect;
            Present(RemoteRdpState.Connecting, new(UiText.Connecting));
            if (window != _window) return;
            if (State == RemoteRdpState.Disconnecting)
            {
                // 通知页面时已被取消，尚未发出 Connect，不会再有断开回调。
                Finish(new(UiText.Disconnected));
                return;
            }
            window.Connect(profile, _password!);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            if (!_disposed && window == _window) Finish(RemoteRdpStatus.ControlFailure(ex));
        }
    }

    /// <summary>先禁止重复提交，再调用可能重入消息循环的 Disconnect。</summary>
    private void BeginDisconnect()
    {
        if (_window is not { } window || State == RemoteRdpState.Disconnecting) return;
        Present(RemoteRdpState.Disconnecting, new(UiText.Disconnecting));
        if (window != _window) return;
        _closeTimer.Start();
        try { window.Disconnect(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // 控件也可能先同步确认断开，随后才抛错。旧操作不能结束已启动的新连接。
            if (window == _window) Finish(RemoteRdpStatus.ControlFailure(ex, disconnecting: true));
        }
    }

    /// <summary>只处理当前窗口的通知。传输建立不代表已登录，断开期间的迟到通知不能恢复画面。</summary>
    private void OnNotice(IRemoteRdpWindow source, RdpPreviewNotice notice)
    {
        if (source != _window || _disposed) return;
        if (notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError)
        {
            var result = RemoteRdpStatus.Ended(notice, _logonFailure, source.AuthenticationWarning);
            if (State == RemoteRdpState.Disconnecting && _reconnect is { } next && !result.Error)
            {
                _reconnect = null;
                ReleaseWindow();
                Start(next);
            }
            else Finish(result);
            return;
        }
        if (State == RemoteRdpState.Disconnecting)
        {
            // 重连等待期间若 Windows 拒绝了凭据，不能再把同一密码提交一次。
            if (_reconnect != null && notice.Kind == RdpPreviewEvent.LogonNotice &&
                RemoteRdpStatus.Logon(notice.Code) is { Error: true } failure)
            {
                _logonFailure = failure;
                _reconnect = null;
                ForgetPassword();
            }
            return;
        }
        switch (notice.Kind)
        {
            case RdpPreviewEvent.Connected when State == RemoteRdpState.Connecting:
                Present(RemoteRdpState.SigningIn, new(UiText.RdpConnected));
                break;
            case RdpPreviewEvent.LogonNotice:
                var login = RemoteRdpStatus.Logon(notice.Code);
                if (login.Error)
                {
                    // 如果用户之后在 Windows 界面内改用其他凭据，不再重试原密码。
                    ForgetPassword();
                    _logonFailure = login;
                }
                Present(RemoteRdpState.SigningIn, login);
                break;
            case RdpPreviewEvent.LoginComplete:
                _logonFailure = null;
                Present(RemoteRdpState.Connected, RemoteRdpStatus.SignedIn(Profile!, source.ClipboardEnabled));
                break;
        }
    }

    /// <summary>同时刷新当前预览和首页，不触发任何本机账户或会话操作。</summary>
    private void Present(RemoteRdpState state, RemoteRdpStatus status)
    {
        State = state;
        Status = status;
        _window?.Present(status);
        Changed?.Invoke();
    }

    /// <summary>停止等待失去响应的控件，保留可见提示，必须由用户再次提交。</summary>
    internal void DisconnectTimedOut()
    {
        if (State == RemoteRdpState.Disconnecting)
            Finish(new(UiText.RemoteRdpDisconnectFailed, true));
    }

    /// <summary>本轮结束，所有操作只作用于当前远程窗口。</summary>
    private void Finish(RemoteRdpStatus status)
    {
        _reconnect = null;
        ForgetPassword();
        ReleaseWindow();
        Profile = null;
        Present(RemoteRdpState.Idle, status);
    }

    /// <summary>先移除窗口引用和通知，再释放 ActiveX，避免旧回调干扰后续请求。</summary>
    private void ReleaseWindow()
    {
        _closeTimer.Stop();
        var window = _window;
        _window = null;
        if (window == null) return;
        window.Notice -= OnNotice;
        window.CloseRequested -= Disconnect;
        window.Dispose();
    }

    /// <summary>清除仅供原目标重连使用的密码。</summary>
    private void ForgetPassword()
    {
        _password?.Dispose();
        _password = null;
    }

    /// <summary>应用退出时同步释放自己的预览与计时器，原生控件负责关闭仍在进行的连接。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Changed = null;
        Finish(new(UiText.Disconnected));
        _closeTimer.Dispose();
    }
}
