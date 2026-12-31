/*
 * 文件职责：在独立的 ActiveX 实例中连接用户指定的 Windows 远程桌面。
 * 每个实例只发起一次连接。重连由宿主在旧连接结束后创建新实例，身份、选项和回调互不复用。
 */
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Sidetto.Windows.Interop;
using static Sidetto.Windows.RemoteDesktop.RdpActiveX;

namespace Sidetto.Windows.RemoteDesktop;

/// <summary>区分两项可配置输入失败。只向界面返回固定文案，原生异常仅用于获取错误码。</summary>
internal sealed class RemoteRdpInputException(bool clipboard, Exception inner)
    : InvalidOperationException(clipboard ? UiText.RemoteRdpClipboardRejected : UiText.RemoteRdpMouseRejected, inner);

internal sealed class RemoteRdpPreviewControl : AxHost
{
    internal static readonly Size Resolution = new(1920, 1080);
    private readonly (int Id, Delegate Handler)[] _handlers;
    private bool _started, _active, _disconnecting, _passwordWasSet;

    internal event Action<RdpPreviewNotice>? Notice;
    internal bool AuthenticationWarning { get; private set; }

    /// <summary>只准备连接点委托。用户点击连接后才创建原生控件。</summary>
    internal RemoteRdpPreviewControl() : base(ActiveXClassId.ToString("B"))
    {
        SetStyle(ControlStyles.UserPaint, false);
        TabStop = true;
        _handlers =
        [
            (1, (Action)(() => Report(new(RdpPreviewEvent.Connecting)))),
            (2, (Action)(() => Report(new(RdpPreviewEvent.Connected)))),
            (3, (Action)(() => Report(new(RdpPreviewEvent.LoginComplete)))),
            (4, (Action<int>)(code => Report(new(RdpPreviewEvent.Disconnected, code, ExtendedReason())))),
            (10, (Action<int>)(code => Report(new(RdpPreviewEvent.FatalError, code)))),
            (18, (Action)(() => AuthenticationWarning = true)),
            (22, (Action<int>)(code => Report(new(RdpPreviewEvent.LogonNotice, code))))
        ];
    }

    /// <summary>配置并读回普通 RDP 目标及安全选项。此步骤不提交密码，不访问网络。</summary>
    internal void Prepare(RemoteRdpProfile profile)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_started) throw new InvalidOperationException(UiText.AlreadyConnected);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException(UiText.RdpSta);
        if (InvokeRequired) throw new InvalidOperationException(UiText.RdpThread);
        if (Parent != null && !IsHandleCreated) _ = Handle;
        CreateControl();

        object client = GetOcx() ?? throw new InvalidOperationException(UiText.RdpNotCreated);
        object advanced = Read(client, "AdvancedSettings9") ?? throw new InvalidOperationException(UiText.RdpAdvanced);
        object secured = Read(client, "SecuredSettings2") ?? throw new InvalidOperationException(UiText.SecuredSettingsMissing);

        SetComProperty(client, "Server", profile.Server);
        SetNumber(advanced, "RDPPort", profile.Port);
        // 让 Windows 验证服务器并显示身份警告。避免自动接受证书或在后台重复提交凭据。
        SetFlag(advanced, "PublicMode", true);
        SetFlag(advanced, "NegotiateSecurityLayer", true);
        SetFlag(advanced, "EnableCredSspSupport", true);
        SetNumber(advanced, "AuthenticationLevel", 2);
        SetFlag(advanced, "EnableAutoReconnect", false);
        SetNumber(secured, "KeyboardHookMode", 1);
        SetNumber(advanced, "EnableWindowsKey", 1);
        SetNumber(client, "DesktopWidth", Resolution.Width);
        SetNumber(client, "DesktopHeight", Resolution.Height);
        EnableZoom(client);
        SetFlag(advanced, "SmartSizing", true);
        try { ConfigureClipboard(client, profile.ShareClipboard); }
        catch (Exception ex) when (IsControlError(ex)) { throw new RemoteRdpInputException(clipboard: true, ex); }
        try { ConfigureRelativeMouse(client, profile.RelativeMouseMode); }
        catch (Exception ex) when (IsControlError(ex)) { throw new RemoteRdpInputException(clipboard: false, ex); }

        SetComProperty(client, "UserName", profile.UserName);
        SetComProperty(client, "Domain", profile.Domain);
        // 身份与目标需一并核对，出错时不将用户输入拼进异常。
        if (!Matches("Server", profile.Server) || !Matches("UserName", profile.UserName) || !Matches("Domain", profile.Domain))
            throw new InvalidOperationException(UiText.RemoteRdpSetupFailed);

        bool Matches(string property, string value) =>
            string.Equals(Read(client, property) as string ?? "", value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>在本次连接的目标已核对后提交密码。Connect 返回时 Windows 可能仍在协商或等待登录。</summary>
    internal void Connect(RemoteRdpProfile profile, SecureString password)
    {
        if (password.Length == 0) throw new ArgumentException(UiText.EnterPassword);
        Prepare(profile);
        _started = true;
        try
        {
            var client = GetOcx()!;
            PutPassword(client, password, ref _passwordWasSet);
            _active = true;
            InvokeComMethod(client, "Connect");
        }
        catch
        {
            ResetPassword();
            throw;
        }
    }

    /// <summary>只请求关闭本控件的传输。异步完成以 OnDisconnected 为准。</summary>
    internal void Disconnect()
    {
        if (!_active || _disconnecting) return;
        _disconnecting = true;
        try { InvokeComMethod(GetOcx()!, "Disconnect"); }
        finally { ResetPassword(); }
    }

    /// <summary>登录后若客户端已明确关闭共享，通知宿主。读回开启不能证明服务器允许两个方向。</summary>
    internal bool? ReadClipboardSetting()
    {
        try
        {
            if (GetOcx() is { } client && Read(client, "AdvancedSettings9") is { } settings)
                return Read(settings, "RedirectClipboard") as bool?;
        }
        catch (Exception ex) when (IsControlError(ex)) { }
        return null;
    }

    /// <summary>通过 IMsTscAxEvents 订阅当前连接的事件。</summary>
    protected override void CreateSink()
    {
        base.CreateSink();
        foreach (var (id, handler) in _handlers)
            ComEventsHelper.Combine(GetOcx()!, RdpEventsId, id, handler);
    }

    /// <summary>解除本次连接的委托，并在原生对象释放前重试密码清理。</summary>
    protected override void DetachSink()
    {
        ResetPassword();
        if (GetOcx() is { } client)
            foreach (var (id, handler) in _handlers)
                ComEventsHelper.Remove(client, RdpEventsId, id, handler);
        base.DetachSink();
    }

    /// <summary>应用退出或连接异常时，尽力断开仍在进行的这次连接。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            Notice = null;
            try { Disconnect(); }
            catch (Exception ex) when (IsControlError(ex)) { }
            ResetPassword();
        }
        base.Dispose(disposing);
    }

    /// <summary>先消除敏感状态，再将通知排到 COM 回调之后，避免在回调栈内销毁或重建控件。</summary>
    private void Report(RdpPreviewNotice notice)
    {
        if (notice.Kind == RdpPreviewEvent.Disconnected) _active = false;
        if (notice.Kind == RdpPreviewEvent.LoginComplete) AuthenticationWarning = false;
        if (notice.Kind is RdpPreviewEvent.Disconnected or RdpPreviewEvent.FatalError or RdpPreviewEvent.LoginComplete ||
            notice.Kind == RdpPreviewEvent.LogonNotice && notice.Code is not (-2 or -3 or -4))
            ResetPassword();
        if (!Disposing && IsHandleCreated && Notice != null)
            BeginInvoke(() => Notice?.Invoke(notice));
    }

    /// <summary>读不到扩展原因时仍保留 OnDisconnected 的主原因码。</summary>
    private int ExtendedReason()
    {
        try { return Convert.ToInt32(Read(GetOcx()!, "ExtendedDisconnectReason"), CultureInfo.InvariantCulture); }
        catch (Exception ex) when (IsControlError(ex)) { return 0; }
    }

    /// <summary>原生对象关闭中可能暂时拒绝重置。释放前会再试一次。</summary>
    private void ResetPassword()
    {
        if (!_passwordWasSet) return;
        try
        {
            if (GetOcx() is not IMsRdpClientNonScriptable client) return;
            client.ResetPassword();
            _passwordWasSet = false;
        }
        catch (Exception ex) when (IsControlError(ex)) { }
    }

    /// <summary>识别控件失效和可选的诊断属性不可读等情况。</summary>
    private static bool IsControlError(Exception ex) => ex is COMException or InvalidComObjectException or
        TargetInvocationException or InvalidOperationException or InvalidCastException or MissingMemberException;

    /// <summary>核对数值选项，包括返回无符号整数的安全级别。</summary>
    private static void SetNumber(object target, string name, int value)
    {
        SetComProperty(target, name, value);
        VerifyIntegerProperty(target, name, value);
    }

    /// <summary>核对开关，避免沿用与用户选择不符的系统默认值。</summary>
    private static void SetFlag(object target, string name, bool value)
    {
        SetComProperty(target, name, value);
        VerifyBooleanProperty(target, name, value);
    }
}
