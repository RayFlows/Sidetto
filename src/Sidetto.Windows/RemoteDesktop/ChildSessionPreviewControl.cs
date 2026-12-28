/*
 * 文件名称：ChildSessionPreviewControl.cs
 * 文件职责：
 *   承载 Windows 自带的 MsRdpClient10 ActiveX，并强制将连接目标限定为本机子会话。
 *
 * 安全与生命周期约束：
 *   - 仅支持 Windows x64、WinForms STA UI 线程和受支持的 MsRdpClient10 ActiveX。
 *   - 连接前必须启用子会话功能；本控件不会擅自修改系统级开关。
 *   - ConnectToChildSession 必须成功写入后才调用 Connect；任何配置异常都直接失败。
 *   - 服务器名固定为 localhost，不接受远端地址，不存在回退主桌面或普通 RDP 的分支。
 *   - DisconnectPreview 只关闭预览连接，不注销子会话；注销操作由 Core 的终止器负责。
 *   - 活动预览切换音频模式时需先断开，再由宿主重新连接；该流程不注销子会话。
 *   - 窗口化预览获得键盘焦点时，Alt+Tab 和 Win 键由 RDP 转发给子会话。
 *   - 可选登录凭据只提交给本机 RDP ActiveX，且在登录结果、断开或错误时请求清除。
 *   - 默认不播放子会话音频；调用方可显式选择转发到本机音频设备。
 *   - ActiveX 的连接是异步的；ConnectPreview 返回仅表示连接请求已发出。
 *
 * COM 互操作说明：
 *   本实现通过 IDispatch 访问系统控件，避免将目标机器生成的互操作程序集复制进仓库。
 *   运行时仍需要 Windows 系统已注册微软 RDP ActiveX 控件；部署前须在目标 Windows 版本实测。
 */

using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Interop;
using Sidetto.Windows.RemoteDesktop.Interop;

namespace Sidetto.Windows.RemoteDesktop;

/// <summary>
/// 可放入 WinForms 容器的本机子会话 RDP 预览控件。
/// </summary>
public sealed class ChildSessionPreviewControl : AxHost
{
    private static readonly Guid ActiveXClassId = new("8B918B82-7985-4C24-89DF-C33AD2BBFBCD");
    private const string ChildSessionProperty = "ConnectToChildSession";
    private const string LoopbackServerName = "localhost";

    // 控制模式下允许 Windows 组合键进入子会话；观看模式必须把它压成 0，让系统组合键留在本机。
    private const int SendSystemShortcutsToRemote = 1;
    private const int KeepSystemShortcutsLocal = 0;
    private static readonly Guid RdpEventsId = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");
    private readonly Func<ISessionInspector> _sessionInspectorFactory;
    private ChildSessionAudioMode _audioMode;
    private ChildSessionPreviewSettings _settings;
    private bool _isPrepared;
    private bool _relativeMouseConfigured;
    private bool _inputBlocked;
    private bool _waitingForConnection;
    private bool _rdpPasswordWasSet;
    private bool _rdpIdentityWasSet;
    private SessionId? _connectionTarget;
    private SessionId? _expectedConnectionTarget;
    private RdpPreviewNotice? _lastNotice;
    private RemoteDesktopDisplay? _display;

    /// <summary>在控件所属 UI 线程报告连接进度。每次连接重新开始记录，相邻相同的通知只发一次。</summary>
    public event Action<RdpPreviewNotice>? ConnectionNotice;

    /// <summary>本次连接已经核对的子会话编号，用于宿主在确认注销时比对目标。新连接会清除旧编号。</summary>
    public SessionId? VerifiedConnectionTarget => _connectionTarget;

    /// <summary>只向已经核验本轮子会话的宿主提供桌面尺寸。登录界面、断开中及旧目标都不能使用。</summary>
    internal RemoteDesktopDisplay? DisplayFor(SessionId child) =>
        LoginCompleted && !DisconnectPending && FatalError == null && _connectionTarget == child ? _display : null;

    /// <summary>本次连接最后一次 OnLogonError 通知的原始值。该事件也能表示登录进度，零同样是有效通知。</summary>
    public int? LastLogonNotice { get; private set; }

    /// <summary>控件是否已为本次连接报告 OnLoginComplete。桌面可用性仍由 WTS 核验。</summary>
    public bool LoginCompleted { get; private set; }

    /// <summary>本机已请求断开，正在等待 ActiveX 通知。此时 Connected 仍可能返回已连接，输入窗口已开始销毁。</summary>
    public bool DisconnectPending { get; private set; }

    /// <summary>本次连接的致命错误码；没有收到对应通知时为空。</summary>
    public int? FatalError { get; private set; }

    /// <summary>本次连接的主动或被动断开原因，按控件的原始编码保留。</summary>
    public int? DisconnectReason { get; private set; }

    /// <summary>本次连接断开时 ActiveX 报告的扩展原因；未收到断开通知或无法读取时为空。</summary>
    public int? ExtendedDisconnectReason { get; private set; }

    /// <summary>
    /// 获取本控件使用的子会话音频输出模式。
    /// </summary>
    public ChildSessionAudioMode AudioMode => _audioMode;

    /// <summary>下一次连接是否允许双向共享剪贴板。已建立的连接继续使用原来的设置。</summary>
    [System.ComponentModel.DefaultValue(true)]
    public bool ShareClipboard { get; set; } = true;

    /// <summary>
    /// 获取本控件当前使用的远端分辨率和本地预览显示设置。
    /// </summary>
    public ChildSessionPreviewSettings Settings => _settings;

    /// <summary>本预览显式选择的游戏鼠标模式。每个新宿主默认使用普通桌面操作。</summary>
    public bool RelativeMouseMode { get; private set; }

    /// <summary>账户窗口只提交本次选择。由原有连接配置步骤应用，不提前创建控件。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool? RelativeMouseForConnection { get; set; }

    /// <summary>
    /// 在建立连接前协商 ActiveX 自身的鼠标坐标模式。已连接时的热切换由 <see cref="ChildMouseRelay"/> 提供。
    /// </summary>
    public void SetRelativeMouseMode(bool enabled)
    {
        EnsureUiThread();
        var state = GetConnectionState();
        if (state != RdpPreviewConnectionState.Disconnected)
            throw new InvalidOperationException(UiText.NativeMouse);
        PreparePreview();
        ConfigureRelativeMouse(GetActiveXOrThrow(), enabled);
        RelativeMouseMode = enabled;
        _relativeMouseConfigured = true;
    }

    /// <summary>本机键鼠当前是否已被阻止进入子会话。期望状态在每次登录完成后由宿主重新施加。</summary>
    public bool InputBlocked => _inputBlocked && IsHandleCreated && RdpInputWindowControl.IsBlocked(Handle);

    /// <summary>
    /// 阻止或恢复本机键鼠进入子会话。只操作当前连接的原生输入窗口与系统组合键范围，
    /// 不重建连接；任何一步未确认时保留阻断状态并返回 false。
    /// </summary>
    /// <param name="blocked">true 表示进入观看模式，本机键鼠不再送入子会话。</param>
    /// <returns>已读回目标状态时返回 true。未登录或未能验证输入状态时返回 false。</returns>
    public bool SetInputBlocked(bool blocked)
    {
        EnsureUiThread();
        LastInputBlockFailure = null;
        if (DisconnectPending)
        {
            LastInputBlockFailure = UiText.ClosingPreview;
            return false;
        }

        try
        {
            if (!IsHandleCreated || !LoginCompleted || GetConnectionState() != RdpPreviewConnectionState.Connected)
            {
                _inputBlocked = false;
                LastInputBlockFailure = UiText.LoginPending;
                return false;
            }

            nint hostWindow = Handle;
            // 先确认系统组合键归属，再开放原生输入，避免切换失败时短暂放行。
            if (!TryApplyKeyboardHookMode(blocked, out string? hookFailure))
            {
                LastInputBlockFailure = hookFailure;
                FailClosed(hostWindow);
                return false;
            }

            RdpInputBlockResult window = RdpInputWindowControl.SetEnabled(hostWindow, !blocked);
            switch (window)
            {
                case RdpInputBlockResult.WindowMissing:
                    _inputBlocked = false;
                    LastInputBlockFailure = UiText.InputWindowMissing;
                    return false;
                case RdpInputBlockResult.Failed:
                    LastInputBlockFailure = UiText.InputReadback;
                    FailClosed(hostWindow);
                    return false;
            }

            // 解除阻断后必须让输入窗口重新持有焦点：被禁用期间系统已把焦点移走，
            // 仅重新启用窗口不会让 RDP 自动恢复输入转发。
            if (!blocked && GetConnectionState() == RdpPreviewConnectionState.Connected
                && !RdpInputWindowControl.TryFocusInputWindow(hostWindow))
            {
                LastInputBlockFailure = UiText.InputFocus;
                FailClosed(hostWindow);
                return false;
            }

            _inputBlocked = blocked;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // 句柄、COM 属性或原生调用都可能在保护范围外抛错；任何异常都按「未确认隔离」处理。
            LastInputBlockFailure = ex.GetBaseException().Message;
            TryFailClosed();
            return false;
        }
    }

    /// <summary>最近一次输入阻断未能确认的原因，成功或未尝试时为空。</summary>
    public string? LastInputBlockFailure { get; private set; }

    /// <summary>把控件推回最严格的隔离状态：继续禁用输入窗口，并让系统组合键留在本机。</summary>
    private void FailClosed(nint hostWindow)
    {
        var window = RdpInputWindowControl.SetEnabled(hostWindow, enabled: false);
        _inputBlocked = TryApplyKeyboardHookMode(blocked: true, out _) && window == RdpInputBlockResult.Applied;
    }

    /// <summary>句柄之外的保护：即使读不到控件句柄也要尽力压回阻断状态。</summary>
    private void TryFailClosed()
    {
        _inputBlocked = false;
        try
        {
            if (!IsHandleCreated)
            {
                return;
            }

            nint hostWindow = Handle;
            FailClosed(hostWindow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // 控件正在销毁时无法再施加隔离，调用方已经按失败处理。
        }
    }

    /// <summary>
    /// 立即把系统组合键的归属写入 RDP 控件并读回。失败时返回 false；
    /// 调用方必须把它当成隔离未建立，而不是只记录设置值。
    /// </summary>
    /// <param name="blocked">是否处于观看模式。</param>
    /// <param name="failure">失败原因，成功时为空。</param>
    private bool TryApplyKeyboardHookMode(bool blocked, out string? failure)
    {
        failure = null;
        try
        {
            if (!IsHandleCreated)
            {
                failure = UiText.RdpDisposed;
                return false;
            }

            int hookMode = blocked ? KeepSystemShortcutsLocal : SendSystemShortcutsToRemote;
            object securedSettings = GetComProperty(GetActiveXOrThrow(), "SecuredSettings2")
                ?? throw new InvalidOperationException(UiText.SecuredSettingsMissing);
            SetComProperty(securedSettings, "KeyboardHookMode", hookMode);
            object? actual = GetComProperty(securedSettings, "KeyboardHookMode");
            if (actual is null
                || Convert.ToInt32(actual, System.Globalization.CultureInfo.InvariantCulture) != hookMode)
            {
                failure = string.Format(UiText.HookModeMismatch, actual?.ToString() ?? UiText.EmptyValue, hookMode);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            failure = ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>配置 Windows 的相对输入协商与坐标模式。旧版控件只提供后者，实际游戏兼容性由宿主试用判断。</summary>
    private void ConfigureRelativeMouse(object activeX, bool enabled)
    {
        try
        {
            object settings = GetComProperty(activeX, "AdvancedSettings9")
                ?? throw new InvalidOperationException(UiText.MouseSettingsMissing);
            object value = enabled;
            try
            {
                ((IMsRdpExtendedSettings)activeX).SetProperty("AllowRelativeMouseMode", ref value);
                // 下面的坐标模式可能单独失败。下次连接必须重新协商，不能把半生效的设置带给另一个账户。
                _relativeMouseConfigured = true;
            }
            catch (COMException ex) when (ex.HResult is unchecked((int)0x80070057) or unchecked((int)0x80020006)
                or unchecked((int)0x80020003) or unchecked((int)0x80004001))
            {
                // 较早的 mstscax 没有独立的协商开关，继续核对其 AdvancedSettings 相对坐标模式。
            }
            if (enabled || Convert.ToBoolean(GetComProperty(settings, "RelativeMouseMode"),
                    System.Globalization.CultureInfo.InvariantCulture))
            {
                SetComProperty(settings, "RelativeMouseMode", enabled);
                _relativeMouseConfigured = true;
            }
            VerifyBooleanProperty(settings, "RelativeMouseMode", enabled);
        }
        catch (Exception ex) when (ex is TargetInvocationException or COMException or MissingMethodException
            or InvalidCastException or InvalidOperationException)
        {
            throw new InvalidOperationException(UiText.MouseRejected, UnwrapComException(ex));
        }
    }

    /// <summary>
    /// 更新远端分辨率或本地预览显示策略。
    /// </summary>
    /// <param name="settings">通过构造函数完成校验的完整预览设置。</param>
    /// <exception cref="ArgumentNullException">设置对象为空时抛出。</exception>
    /// <exception cref="InvalidOperationException">
    /// 连接正在建立时，或连接中请求改变远端分辨率时抛出。
    /// </exception>
    /// <remarks>
    /// 已连接时允许只修改 SmartSizing 显示模式；远端桌面宽高由 RDP 在连接时协商，
    /// 因此要更改宽高必须先断开预览。设置不会注销子会话。
    /// </remarks>
    public void SetSettings(ChildSessionPreviewSettings settings)
    {
        EnsureUiThread();
        ArgumentNullException.ThrowIfNull(settings);

        RdpPreviewConnectionState connectionState = GetConnectionState();
        if (connectionState == RdpPreviewConnectionState.Connecting)
        {
            throw new InvalidOperationException(UiText.PreviewBusy);
        }

        if (connectionState == RdpPreviewConnectionState.Connected
            && settings.Resolution != _settings.Resolution)
        {
            throw new InvalidOperationException(UiText.DisconnectResolution);
        }

        if (_settings == settings)
        {
            return;
        }

        if (_isPrepared)
        {
            object activeX = GetActiveXOrThrow();
            if (connectionState == RdpPreviewConnectionState.Connected)
            {
                ConfigurePreviewScaling(activeX, settings.ScalingMode);
            }
            else
            {
                ConfigureDisplaySettings(activeX, settings);
            }
        }

        _settings = settings;
    }

    /// <summary>
    /// 设置下一次连接使用的音频输出模式。
    /// </summary>
    /// <param name="audioMode">不播放子会话声音，或将其转发到本机。</param>
    /// <exception cref="ArgumentOutOfRangeException">指定了未支持的音频模式。</exception>
    /// <exception cref="InvalidOperationException">预览当前正在连接或已连接时抛出。</exception>
    public void SetAudioMode(ChildSessionAudioMode audioMode)
    {
        EnsureUiThread();
        ValidateAudioMode(audioMode);

        if (GetConnectionState() != RdpPreviewConnectionState.Disconnected)
        {
            throw new InvalidOperationException(UiText.DisconnectAudioMode);
        }

        if (_audioMode == audioMode)
        {
            return;
        }

        if (_isPrepared)
        {
            ConfigureAudioMode(GetActiveXOrThrow(), audioMode);
        }

        _audioMode = audioMode;
    }

    /// <summary>
    /// 修改子会话音频模式；若预览正在连接或已经连接，则先断开当前预览，
    /// 由调用方在控件变为 Disconnected 后重新发起连接。
    /// </summary>
    /// <param name="audioMode">不播放子会话声音，或将其转发到本机。</param>
    /// <returns>当前预览需要重新连接时返回 true。</returns>
    /// <exception cref="ArgumentOutOfRangeException">指定了未支持的音频模式。</exception>
    /// <exception cref="InvalidOperationException">无法读取或断开当前预览连接时抛出。</exception>
    public bool RequestAudioModeChange(ChildSessionAudioMode audioMode)
    {
        EnsureUiThread();
        ValidateAudioMode(audioMode);

        if (_audioMode == audioMode)
        {
            return false;
        }

        if (GetConnectionState() == RdpPreviewConnectionState.Disconnected)
        {
            SetAudioMode(audioMode);
            return false;
        }

        // RDP 音频重定向只能在下一次连接协商时应用，因此先保留目标模式，再断开旧连接。
        DisconnectPreview();
        _audioMode = audioMode;
        return true;
    }

    /// <summary>
    /// 建立新子会话，或仅重连指定的原有子会话。需要在运行 WinForms 消息循环的宿主线程调用。
    /// 已连接时只核验，不发起重复连接；超时、取消及身份变更只断开本次发起的预览。
    /// </summary>
    /// <param name="expected">新建传空；重连须传入之前保存的子会话编号。</param>
    /// <param name="cancellationToken">取消握手，不注销任何会话。</param>
    /// <param name="credentials">可选的本次 Windows 登录凭据；不会由控件持久化。</param>
    /// <returns>已由 WTS 确认的活动子会话。</returns>
    public async Task<SessionSnapshot> ConnectAndVerifyAsync(
        SessionId? expected = null,
        CancellationToken cancellationToken = default,
        WindowsChildSessionCredentials? credentials = null)
    {
        EnsureUiThread();
        cancellationToken.ThrowIfCancellationRequested();
        if (!Application.MessageLoop || _waitingForConnection)
        {
            throw new InvalidOperationException(UiText.MissingLoop);
        }

        ISessionInspector inspector = CreateSessionInspector();
        if (expected.HasValue && inspector.TryGetChildSession()?.Id != expected)
        {
            throw new InvalidOperationException(UiText.SessionReplaced);
        }

        bool initiated = false;
        SessionSnapshot? lastObservedChild = null;
        _waitingForConnection = true;
        try
        {
            if (GetConnectionState() == RdpPreviewConnectionState.Disconnected)
            {
                StartPreviewConnection(credentials, expected);
                initiated = true;
            }

            long start = Environment.TickCount64;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                RdpPreviewConnectionState state = GetConnectionState();
                lastObservedChild = inspector.TryGetChildSession();
                if (expected.HasValue && lastObservedChild is not null && lastObservedChild.Id != expected)
                {
                    throw new InvalidOperationException(string.Format(UiText.WrongReconnect, expected, lastObservedChild.Id));
                }
                if (state == RdpPreviewConnectionState.Connected && lastObservedChild?.IsDesktopReady == true)
                {
                    SessionSnapshot child = VerifyConnectedChildSession();
                    if (expected.HasValue && child.Id != expected)
                    {
                        throw new InvalidOperationException(UiText.IdentityChanged);
                    }

                    return child;
                }

                if (state == RdpPreviewConnectionState.Disconnected && Environment.TickCount64 - start > 500)
                {
                    int extended = ExtendedDisconnectReason ?? ReadExtendedDisconnectReason();
                    throw new InvalidOperationException(
                        RdpErrorDescription.DescribeConnectionLost(DisconnectReason, extended, FatalError));
                }

                if (Environment.TickCount64 - start > 30000)
                {
                    string stateQuery = lastObservedChild?.StateQueryError is int error
                        ? string.Format(UiText.WtsError, error)
                        : string.Empty;
                    throw new TimeoutException(
                        string.Format(UiText.SessionTimeout, state, lastObservedChild?.Id.ToString() ?? UiText.UnassignedId, stateQuery, lastObservedChild?.IsLocked?.ToString() ?? UiText.Unknown, LoginCompleted, LastLogonNotice?.ToString() ?? UiText.NotReceived));
                }

                await Task.Delay(100, cancellationToken);
            }
        }
        catch
        {
            if (initiated && !IsDisposed && GetConnectionState() != RdpPreviewConnectionState.Disconnected)
            {
                DisconnectPreview();
            }

            throw;
        }
        finally
        {
            _waitingForConnection = false;
        }
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件的 WinForms 容器。
    /// </summary>
    public ChildSessionPreviewControl()
        : this(
            static () => new WindowsSessionInspector(),
            ChildSessionAudioMode.DoNotPlay,
            ChildSessionPreviewSettings.Default)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件，并注入会话观察器工厂。
    /// </summary>
    /// <param name="sessionInspectorFactory">创建会话观察器的工厂。</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="sessionInspectorFactory"/> 为 null 时抛出。
    /// </exception>
    public ChildSessionPreviewControl(Func<ISessionInspector> sessionInspectorFactory)
        : this(sessionInspectorFactory, ChildSessionAudioMode.DoNotPlay, ChildSessionPreviewSettings.Default)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件，并指定子会话音频输出策略。
    /// </summary>
    /// <param name="audioMode">本连接的子会话音频输出模式。</param>
    public ChildSessionPreviewControl(ChildSessionAudioMode audioMode)
        : this(static () => new WindowsSessionInspector(), audioMode, ChildSessionPreviewSettings.Default)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件并指定初始预览显示设置。
    /// </summary>
    /// <param name="settings">远端分辨率与本地显示方式。</param>
    /// <param name="audioMode">本连接的子会话音频输出策略。</param>
    /// <exception cref="ArgumentNullException">设置对象为空时抛出。</exception>
    /// <exception cref="ArgumentOutOfRangeException">音频模式不受支持时抛出。</exception>
    public ChildSessionPreviewControl(
        ChildSessionPreviewSettings settings,
        ChildSessionAudioMode audioMode = ChildSessionAudioMode.DoNotPlay)
        : this(static () => new WindowsSessionInspector(), audioMode, settings)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件，注入会话观察器工厂并指定音频输出策略。
    /// </summary>
    /// <param name="sessionInspectorFactory">创建会话观察器的工厂。</param>
    /// <param name="audioMode">本连接的子会话音频输出模式。</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="sessionInspectorFactory"/> 为 null 时抛出。
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="audioMode"/> 不是受支持的模式时抛出。
    /// </exception>
    public ChildSessionPreviewControl(
        Func<ISessionInspector> sessionInspectorFactory,
        ChildSessionAudioMode audioMode)
        : this(sessionInspectorFactory, audioMode, ChildSessionPreviewSettings.Default)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件，注入会话观察器工厂并指定初始预览设置。
    /// </summary>
    /// <param name="sessionInspectorFactory">创建会话观察器的工厂。</param>
    /// <param name="settings">远端分辨率与本地显示方式。</param>
    /// <param name="audioMode">本连接的子会话音频输出策略。</param>
    /// <exception cref="ArgumentNullException">观察器工厂或设置对象为空时抛出。</exception>
    /// <exception cref="ArgumentOutOfRangeException">音频模式不受支持时抛出。</exception>
    public ChildSessionPreviewControl(
        Func<ISessionInspector> sessionInspectorFactory,
        ChildSessionPreviewSettings settings,
        ChildSessionAudioMode audioMode = ChildSessionAudioMode.DoNotPlay)
        : this(sessionInspectorFactory, audioMode, settings)
    {
    }

    /// <summary>
    /// 创建系统 RDP ActiveX 控件，注入会话观察器工厂并指定音频和显示设置。
    /// </summary>
    /// <param name="sessionInspectorFactory">创建会话观察器的工厂。</param>
    /// <param name="audioMode">本连接的子会话音频输出策略。</param>
    /// <param name="settings">远端分辨率与本地显示方式。</param>
    /// <exception cref="ArgumentNullException">观察器工厂或设置对象为空时抛出。</exception>
    /// <exception cref="ArgumentOutOfRangeException">音频模式不受支持时抛出。</exception>
    public ChildSessionPreviewControl(
        Func<ISessionInspector> sessionInspectorFactory,
        ChildSessionAudioMode audioMode,
        ChildSessionPreviewSettings settings)
        : base(ActiveXClassId.ToString("B"))
    {
        ValidateAudioMode(audioMode);
        _sessionInspectorFactory = sessionInspectorFactory
            ?? throw new ArgumentNullException(nameof(sessionInspectorFactory));
        _settings = settings
            ?? throw new ArgumentNullException(nameof(settings));
        _audioMode = audioMode;

        SetStyle(ControlStyles.UserPaint, false);
        Dock = DockStyle.Fill;
        TabStop = true;
    }

    /// <summary>
    /// 获取当前控件的连接状态。
    /// </summary>
    /// <returns>根据 Windows RDP ActiveX Connected 属性映射的状态。</returns>
    /// <exception cref="InvalidOperationException">
    /// 控件不是在 STA UI 线程使用，或 ActiveX 返回了未知状态时抛出。
    /// </exception>
    public RdpPreviewConnectionState GetConnectionState()
    {
        EnsureUiThread();

        if (!IsHandleCreated)
        {
            return RdpPreviewConnectionState.Disconnected;
        }

        object activeX = GetActiveXOrThrow();
        object? nativeState = GetComProperty(activeX, "Connected");
        int state = Convert.ToInt32(nativeState, System.Globalization.CultureInfo.InvariantCulture);

        return state switch
        {
            0 => RdpPreviewConnectionState.Disconnected,
            1 => RdpPreviewConnectionState.Connected,
            2 => RdpPreviewConnectionState.Connecting,
            _ => throw new InvalidOperationException(
                string.Format(UiText.ActiveXState, state)),
        };
    }

    /// <summary>
    /// 创建并配置 RDP ActiveX，但不建立任何 Windows 会话连接。
    /// </summary>
    /// <remarks>
    /// 可在正式连接前调用，用于验证当前 Windows 是否注册了兼容的 ActiveX，
    /// 以及控件是否接受所选分辨率、缩放方式和子会话连接属性。
    /// 重复调用是安全的；该方法不会启用系统子会话，也不会创建或注销会话。
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// ActiveX 配置失败或调用线程不是 STA UI 线程时抛出。
    /// </exception>
    public void PreparePreview()
    {
        EnsureUiThread();
        // 首页尚未显示连接窗口时，CreateControl 可能只创建 COM 对象。
        // 在实际宿主中直接准备句柄，让首次连接和环境检查使用同一条路径。
        if (Parent != null && !IsHandleCreated) _ = Handle;
        CreateControl();

        if (_isPrepared)
        {
            return;
        }

        try
        {
            ConfigureChildSessionTarget(GetActiveXOrThrow(), _audioMode, _settings);
            ConfigureClipboard(GetActiveXOrThrow());
            _isPrepared = true;
        }
        catch (Exception ex) when (ex is TargetInvocationException
            or COMException
            or MissingMethodException
            or InvalidCastException
            or ArgumentException)
        {
            throw new InvalidOperationException(
                UiText.FixedResolutionError,
                UnwrapComException(ex));
        }
    }

    /// <summary>
    /// 订阅系统类型库 IMsTscAxEvents 的连接与登录通知。登录通知和桌面可用性分别判断。
    /// </summary>
    protected override void CreateSink()
    {
        base.CreateSink();
        object control = GetActiveXOrThrow();
        ComEventsHelper.Combine(control, RdpEventsId, 1, (Action)OnConnecting);
        ComEventsHelper.Combine(control, RdpEventsId, 2, (Action)OnConnected);
        ComEventsHelper.Combine(control, RdpEventsId, 3, (Action)OnLoginComplete);
        ComEventsHelper.Combine(control, RdpEventsId, 4, (Action<int>)OnRemoteDisconnect);
        ComEventsHelper.Combine(control, RdpEventsId, 10, (Action<int>)OnFatalError);
        ComEventsHelper.Combine(control, RdpEventsId, 22, (Action<int>)OnLogonNotice);
    }

    /// <summary>
    /// 解除控件连接点上的委托，避免关闭预览以后 COM 仍然持有旧窗口。
    /// </summary>
    protected override void DetachSink()
    {
        if (IsHandleCreated) RdpInputWindowControl.ClearCache(Handle);
        _inputBlocked = false;
        TryClearRdpPassword();
        if (GetOcx() is { } control)
        {
            StopTrackingDisplay(control);
            ComEventsHelper.Remove(control, RdpEventsId, 1, (Action)OnConnecting);
            ComEventsHelper.Remove(control, RdpEventsId, 2, (Action)OnConnected);
            ComEventsHelper.Remove(control, RdpEventsId, 3, (Action)OnLoginComplete);
            ComEventsHelper.Remove(control, RdpEventsId, 4, (Action<int>)OnRemoteDisconnect);
            ComEventsHelper.Remove(control, RdpEventsId, 10, (Action<int>)OnFatalError);
            ComEventsHelper.Remove(control, RdpEventsId, 22, (Action<int>)OnLogonNotice);
        }

        _isPrepared = false;
        base.DetachSink();
    }

    /// <summary>每次 Connect 单独绑定尺寸通知。旧委托即使迟到，也只能写回旧连接的记录。</summary>
    private void TrackDisplay(object control)
    {
        StopTrackingDisplay(control);
        _display = new(_settings.Resolution, () => RemoteMonitorBounds.Read(GetActiveXOrThrow()));
        try { ComEventsHelper.Combine(control, RdpEventsId, 12, (Action<int, int>)_display.OnSizeChange); }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or ArgumentException)
        {
            // 尺寸通知仅用于诊断。控件不支持时仍可连接，桌面就绪后直接读取远端显示器边界。
        }
    }

    /// <summary>在复用或销毁控件时撤回上次的尺寸通知。</summary>
    private void StopTrackingDisplay(object control)
    {
        if (_display == null) return;
        try { ComEventsHelper.Remove(control, RdpEventsId, 12, (Action<int, int>)_display.OnSizeChange); }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or ArgumentException)
        {
            // 连接点已经释放时仍需丢弃旧桌面。
        }
        _display = null;
    }

    /// <summary>报告控件进入连接阶段，独立于宿主调用 Connect 的时刻。</summary>
    private void OnConnecting() => ReportNotice(new(RdpPreviewEvent.Connecting));

    /// <summary>报告 RDP 传输已连接，此时 Windows 登录仍可能需要用户操作。</summary>
    private void OnConnected() => ReportNotice(new(RdpPreviewEvent.Connected));

    /// <summary>保留阶段转换和变化的原始码，过滤控件连续报告的同一状态。</summary>
    private void ReportNotice(RdpPreviewNotice notice)
    {
        if (_lastNotice == notice) return;
        _lastNotice = notice;
        ConnectionNotice?.Invoke(notice);
    }

    /// <summary>
    /// 记录当前连接收到的登录完成通知，并清除 RDP ActiveX 暂存的密码。
    /// </summary>
    private void OnLoginComplete()
    {
        if (!LoginCompleted) _display?.OnLoginComplete();
        LoginCompleted = true;
        TryClearRdpPassword();
        ReportNotice(new(RdpPreviewEvent.LoginComplete));
    }

    /// <summary>
    /// 记录连接断开的原始原因，并清除 RDP ActiveX 暂存的密码。
    /// </summary>
    /// <param name="reason">微软 RDP 控件返回的断开原因码。</param>
    private void OnRemoteDisconnect(int reason)
    {
        LoginCompleted = false;
        DisconnectPending = false;
        _inputBlocked = false;
        if (IsHandleCreated) RdpInputWindowControl.ClearCache(Handle);
        int extended = ReadExtendedDisconnectReason();
        DisconnectReason = reason;
        ExtendedDisconnectReason = extended;
        TryClearRdpPassword();
        ReportNotice(new(RdpPreviewEvent.Disconnected, reason, extended));
    }

    /// <summary>
    /// 记录系统控件报告的致命错误，并清除 RDP ActiveX 暂存的密码。
    /// </summary>
    /// <param name="error">OnFatalError 原始数值。</param>
    private void OnFatalError(int error)
    {
        FatalError = error;
        TryClearRdpPassword();
        ReportNotice(new(RdpPreviewEvent.FatalError, error));
    }

    /// <summary>
    /// 保留登录提示或错误的原始数值；沿用现有凭据清理时机，允许用户继续人工登录。
    /// </summary>
    /// <param name="notice">OnLogonError 原始数值，命名空间与 Win32 错误码不同。</param>
    private void OnLogonNotice(int notice)
    {
        LastLogonNotice = notice;
        if (notice != 0)
        {
            TryClearRdpPassword();
        }
        ReportNotice(new(RdpPreviewEvent.LogonNotice, notice));
    }

    /// <summary>
    /// 发起连接到本机子会话的异步预览请求。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 控件状态不允许连接、子会话未启用，或连接目标配置未能确认时抛出。
    /// </exception>
    /// <exception cref="COMException">
    /// RDP ActiveX 无法配置或拒绝连接请求时抛出。
    /// </exception>
    /// <remarks>
    /// 返回后请通过 <see cref="GetConnectionState"/> 和
    /// <see cref="WindowsSessionInspector.TryGetChildSession"/> 轮询最终状态。
    /// ActiveX 的 Connect 方法按 Windows 定义异步启动连接。
    /// </remarks>
    public void ConnectPreview(WindowsChildSessionCredentials? credentials = null) =>
        StartPreviewConnection(credentials, null);

    /// <summary>异步重连已知子会话。提交连接前复核编号，并在登录期间持续按该编号验证目标。</summary>
    public void ReconnectPreview(SessionId expected, WindowsChildSessionCredentials? credentials = null) =>
        StartPreviewConnection(credentials, expected);

    /// <summary>复用同一个已准备、未连接的控件时，完整应用本次账户选项。此步骤不处理登录或凭据。</summary>
    internal void ApplyConnectionOptions()
    {
        EnsureUiThread();
        if (!_isPrepared || GetConnectionState() != RdpPreviewConnectionState.Disconnected)
            throw new InvalidOperationException(UiText.AlreadyConnected);
        // 控件可能已准备过；每次连接前重写模式，确保运行时切换在重连后生效。
        ConfigureAudioMode(GetActiveXOrThrow(), _audioMode);
        ConfigureClipboard(GetActiveXOrThrow());
        ConfigureDisplaySettings(GetActiveXOrThrow(), _settings);
        // ActiveX 会跨连接复用，先恢复登录页的快捷键归属和输入窗口。
        if (!TryApplyKeyboardHookMode(false, out var failure))
            throw new InvalidOperationException(string.Format(UiText.RestoreKeyboard, failure));
        _ = RdpInputWindowControl.SetEnabled(Handle, enabled: true);
        bool relative = RelativeMouseForConnection ?? RelativeMouseMode;
        if (_relativeMouseConfigured || relative)
        {
            ConfigureRelativeMouse(GetActiveXOrThrow(), relative);
            RelativeMouseMode = relative;
            _relativeMouseConfigured = relative || RelativeMouseForConnection == null;
        }
    }

    /// <summary>将本次连接绑定到预期子会话；普通新连接则在首次核验时绑定。凭据只在本次调用中使用。</summary>
    private void StartPreviewConnection(WindowsChildSessionCredentials? credentials, SessionId? expected)
    {
        EnsureUiThread();

        if (GetConnectionState() != RdpPreviewConnectionState.Disconnected)
        {
            throw new InvalidOperationException(UiText.AlreadyConnected);
        }

        ISessionInspector inspector = CreateSessionInspector();
        if (expected.HasValue && inspector.TryGetChildSession()?.Id != expected)
            throw new InvalidOperationException(UiText.NoOriginalSession);
        if (!inspector.IsChildSessionsEnabled())
        {
            throw new InvalidOperationException(
                UiText.EnableFirst);
        }

        // 每次新连接都会重建内部输入窗口，旧句柄缓存必须丢弃。
        if (IsHandleCreated)
        {
            RdpInputWindowControl.ClearCache(Handle);
        }

        PreparePreview();

        try
        {
            ApplyConnectionOptions();
            _expectedConnectionTarget = expected;
            _connectionTarget = null;
            LastLogonNotice = FatalError = DisconnectReason = ExtendedDisconnectReason = null;
            _lastNotice = null;
            LoginCompleted = false;
            DisconnectPending = false;
            // 新连接直到宿主重新施加之前都不处于阻断状态。
            _inputBlocked = false;
            LastInputBlockFailure = null;
            TrackDisplay(GetActiveXOrThrow());
            ConfigureLogonCredentials(GetActiveXOrThrow(), credentials);

            InvokeComMethod(GetActiveXOrThrow(), "Connect");
        }
        catch (Exception ex) when (ex is TargetInvocationException
            or COMException
            or MissingMethodException
            or InvalidCastException
            or ArgumentException)
        {
            TryClearRdpPassword();
            // 连接属性未能设置或 COM 调用失败时立即中止，不允许继续为普通服务器或父桌面建立连接。
            throw new InvalidOperationException(
                UiText.LocalConnectionError,
                UnwrapComException(ex));
        }
    }

    /// <summary>
    /// 判断系统控件能否显示子会话的原生登录或桌面准备画面。仅对已读回本机子会话配置的
    /// 连接开放，并把当前连接绑定到首次确认的独立子会话编号。此判断仅用于人工交互。
    /// </summary>
    /// <returns>可在预览内交由用户处理 Windows 登录时返回 true。</returns>
    public bool CanPresentChildSignIn()
    {
        if (!_isPrepared || GetConnectionState() != RdpPreviewConnectionState.Connected)
        {
            return false;
        }

        ISessionInspector inspector = CreateSessionInspector();
        SessionSnapshot? child = inspector.TryGetChildSession();
        if (child is not { IsChildSession: true } || child.Id == inspector.GetCurrentSession().Id ||
            (_expectedConnectionTarget.HasValue && child.Id != _expectedConnectionTarget))
        {
            return false;
        }

        // 登录桌面期间 WTS 可拒绝查询状态，但仍能返回父子关系。已经消失的旧编号不能放行。
        if (!child.CanPresentSignIn)
        {
            return false;
        }

        _connectionTarget ??= child.Id;
        return _connectionTarget == child.Id;
    }

    /// <summary>
    /// 验证预览已连接到当前父会话的活动子会话，并返回其状态快照。
    /// </summary>
    /// <returns>已核验的子会话状态快照。</returns>
    /// <exception cref="InvalidOperationException">
    /// RDP 控件尚未连接、没有子会话，或子会话身份/状态与预期不符时抛出。
    /// </exception>
    /// <exception cref="System.ComponentModel.Win32Exception">
    /// Windows 原生会话查询失败时抛出。
    /// </exception>
    /// <remarks>
    /// 由于 ActiveX Connect 是异步的，调用方应在连接状态变为 Connected 后调用本方法。
    /// 仅看到控件连接成功，不足以证明目标 Windows 子会话已处于活动状态。
    /// </remarks>
    public SessionSnapshot VerifyConnectedChildSession()
    {
        EnsureUiThread();

        if (GetConnectionState() != RdpPreviewConnectionState.Connected)
        {
            throw new InvalidOperationException(
                UiText.VerifyAfterConnect);
        }

        ISessionInspector inspector = CreateSessionInspector();
        return BindChild(inspector.GetCurrentSession(), inspector.TryGetChildSession());
    }

    /// <summary>仅供显示使用：复用当前请求本轮已核对账户的状态，不在 UI 线程重复查询 WTS。
    /// 发起操作仍使用 VerifyConnectedChildSession 实时读取；登录画面也保留原生复查。</summary>
    internal SessionSnapshot VerifyObservedChild(SessionSnapshot parentSession, SessionSnapshot? childSession)
    {
        EnsureUiThread();
        if (GetConnectionState() != RdpPreviewConnectionState.Connected || DisconnectPending)
            throw new InvalidOperationException(UiText.VerifyAfterConnect);
        return BindChild(parentSession, childSession);
    }

    /// <summary>不论快照来源，均检查父子关系、原连接目标、活动状态和锁定状态。</summary>
    private SessionSnapshot BindChild(SessionSnapshot parentSession, SessionSnapshot? childSession)
    {
        if (childSession is null)
        {
            throw new InvalidOperationException(
                UiText.ChildMissing);
        }

        if (!childSession.IsChildSession || childSession.Id == parentSession.Id
            || (_expectedConnectionTarget.HasValue && childSession.Id != _expectedConnectionTarget)
            || (_connectionTarget.HasValue && childSession.Id != _connectionTarget))
        {
            throw new InvalidOperationException(
                string.Format(UiText.IndependentSessionError, parentSession.Id, childSession.Id));
        }

        if (childSession.ConnectionState != SessionConnectionState.Active)
        {
            throw new InvalidOperationException(
                string.Format(UiText.InactiveSession, childSession.Id, childSession.ConnectionState));
        }

        if (!childSession.IsDesktopReady)
        {
            throw new InvalidOperationException(childSession.IsLocked == true
                ? string.Format(UiText.LockedSession, childSession.Id)
                : string.Format(UiText.UnknownLock, childSession.Id));
        }

        _connectionTarget = childSession.Id;
        return childSession;
    }

    /// <summary>
    /// 创建并校验注入的会话观察器，确保依赖工厂没有返回空实例。
    /// </summary>
    /// <returns>可用于本次操作的会话观察器。</returns>
    /// <exception cref="InvalidOperationException">
    /// 注入的工厂返回 null 时抛出。
    /// </exception>
    private ISessionInspector CreateSessionInspector()
    {
        return _sessionInspectorFactory()
            ?? throw new InvalidOperationException(
                UiText.ObserverMissing);
    }

    /// <summary>
    /// 断开 RDP 预览连接，但保留子会话及其内部进程。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 控件状态不是已连接或正在连接时抛出。
    /// </exception>
    /// <exception cref="COMException">
    /// RDP ActiveX 拒绝断开请求时抛出。
    /// </exception>
    /// <remarks>
    /// 关闭预览与注销子会话是两个独立操作。该方法只调用 ActiveX Disconnect，
    /// 不调用 WTSLogoffSession。
    /// </remarks>
    public void DisconnectPreview()
    {
        EnsureUiThread();
        if (DisconnectPending) return;

        RdpPreviewConnectionState state = GetConnectionState();
        if (state == RdpPreviewConnectionState.Disconnected)
        {
            throw new InvalidOperationException(UiText.NotConnectedPreview);
        }

        // COM 调用期间可能重入宿主的消息循环，先标记断开，旧窗口的缓存由断开回调清除。
        DisconnectPending = true;
        try
        {
            InvokeComMethod(GetActiveXOrThrow(), "Disconnect");
        }
        catch (Exception ex)
        {
            DisconnectPending = false;
            if (ex is TargetInvocationException { InnerException: COMException error })
                throw new InvalidOperationException(string.Format(UiText.RdpRefused, error.HResult), error);
            throw;
        }
        TryClearRdpPassword();
    }

    /// <summary>
    /// 验证当前调用发生在创建 ActiveX 控件的 STA UI 线程。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 当前线程不是 STA，或调用来自另一个 UI 线程时抛出。
    /// </exception>
    private void EnsureUiThread()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(
                UiText.RdpSta);
        }

        if (IsHandleCreated && InvokeRequired)
        {
            throw new InvalidOperationException(
                UiText.RdpThread);
        }
    }

    /// <summary>
    /// 获取已经创建的 ActiveX 实例，避免在 COM 控件未初始化时继续调用反射。
    /// </summary>
    /// <returns>已创建且非空的 RDP ActiveX 对象。</returns>
    /// <exception cref="InvalidOperationException">
    /// ActiveX 控件尚未创建时抛出。
    /// </exception>
    private object GetActiveXOrThrow()
    {
        return GetOcx()
            ?? throw new InvalidOperationException(
                UiText.RdpNotCreated);
    }

    /// <summary>
    /// 将 RDP 控件设置为只连接本机子会话，并请求固定的逻辑桌面分辨率。
    /// </summary>
    /// <param name="activeX">由 AxHost 创建的 RDP COM 控件。</param>
    /// <param name="audioMode">本连接的子会话音频输出模式。</param>
    /// <param name="settings">本连接请求的远端尺寸与本地缩放模式。</param>
    private static void ConfigureChildSessionTarget(
        object activeX,
        ChildSessionAudioMode audioMode,
        ChildSessionPreviewSettings settings)
    {
        // ActiveX 只允许从本机回环目标建立连接；不暴露任何远程主机配置入口。
        SetComProperty(activeX, "Server", LoopbackServerName);

        // ExtendedSettings 是独立的 COM 接口，不能作为 ActiveX 的普通自动化属性读取。
        IMsRdpExtendedSettings extendedSettings = (IMsRdpExtendedSettings)activeX;
        object childSessionValueToSet = true;
        extendedSettings.SetProperty(ChildSessionProperty, ref childSessionValueToSet);
        extendedSettings.GetProperty(ChildSessionProperty, out object childSessionValue);

        object? advancedSettings = GetComProperty(activeX, "AdvancedSettings9")
            ?? throw new InvalidOperationException(UiText.RdpAdvanced);

        // 允许系统协商回环认证；Connect 成功后仍需等待用户登录及 WTS 活动状态。
        SetComProperty(advancedSettings, "EnableCredSspSupport", true);

        // 宿主最大化时 ActiveX 仍处于窗口模式。连接前指定快捷键目标，让系统控件随焦点处理转发。
        // 观看模式需要登录完成后再把归属改回本机，因此这里始终以控制模式建立连接。
        object securedSettings = GetComProperty(activeX, "SecuredSettings2")
            ?? throw new InvalidOperationException(UiText.SecuredSettingsMissing);
        SetComProperty(securedSettings, "KeyboardHookMode", SendSystemShortcutsToRemote);
        SetComProperty(advancedSettings, "EnableWindowsKey", 1);
        VerifyIntegerProperty(securedSettings, "KeyboardHookMode", SendSystemShortcutsToRemote);
        VerifyBooleanProperty(advancedSettings, "EnableWindowsKey", expectedValue: true);

        ConfigureDisplaySettings(activeX, settings);

        // 除非调用方明确要求播放，否则不把后台子会话声音转发到主桌面。
        ConfigureAudioMode(activeX, audioMode);

        // 写入 COM 属性后立即读回；不接受“设置调用没报错，但实际目标或尺寸未生效”的状态。
        VerifyStringProperty(activeX, "Server", LoopbackServerName);
        VerifyBooleanProperty(advancedSettings, "EnableCredSspSupport", expectedValue: true);
        if (!Convert.ToBoolean(childSessionValue, System.Globalization.CultureInfo.InvariantCulture))
        {
            throw new InvalidOperationException(
                string.Format(UiText.RdpPropertyUnconfirmed, ChildSessionProperty));
        }
    }

    /// <summary>
    /// 配置并读回 RDP 远端分辨率与本地 SmartSizing 模式。
    /// </summary>
    /// <param name="activeX">已经创建的 RDP ActiveX 控件。</param>
    /// <param name="settings">需要应用的预览设置。</param>
    private static void ConfigureDisplaySettings(
        object activeX,
        ChildSessionPreviewSettings settings)
    {
        SetComProperty(activeX, "DesktopWidth", settings.Resolution.Width);
        SetComProperty(activeX, "DesktopHeight", settings.Resolution.Height);
        // SmartSizing 默认只缩小。连接前允许超出原像素尺寸，窗口放大时由原生控件同步缩放画面与鼠标。
        // EnableZoom 为只写属性，只在 SmartSizing 开启时生效。1:1 模式仍然使用远端像素。
        object enableZoom = true;
        try { ((IMsRdpExtendedSettings)activeX).SetProperty("EnableZoom", ref enableZoom); }
        catch (COMException ex) when (ex.HResult is unchecked((int)0x80070057) or unchecked((int)0x80020006)
            or unchecked((int)0x80020003) or unchecked((int)0x80004001))
        {
            // 较旧的系统控件可能没有此属性，继续使用其支持的原生自适应缩小。
        }
        ConfigurePreviewScaling(activeX, settings.ScalingMode);

        // 写入后读回，避免将未被 ActiveX 接受的分辨率当成已应用设置。
        VerifyIntegerProperty(activeX, "DesktopWidth", settings.Resolution.Width);
        VerifyIntegerProperty(activeX, "DesktopHeight", settings.Resolution.Height);
    }

    /// <summary>
    /// 配置并读回 RDP ActiveX 的本地预览缩放策略。
    /// </summary>
    /// <param name="activeX">已经创建的 RDP ActiveX 控件。</param>
    /// <param name="scalingMode">1:1 原像素显示或自适应显示。</param>
    private static void ConfigurePreviewScaling(object activeX, PreviewScalingMode scalingMode)
    {
        object advancedSettings = GetComProperty(activeX, "AdvancedSettings9")
            ?? throw new InvalidOperationException(UiText.RdpAdvanced);
        bool smartSizing = scalingMode == PreviewScalingMode.Adaptive;
        SetComProperty(advancedSettings, "SmartSizing", smartSizing);
        VerifyBooleanProperty(advancedSettings, "SmartSizing", smartSizing);
    }

    /// <summary>复用控件时重新协商剪贴板。核对失败时停止连接，避免沿用上一次的共享设置。</summary>
    private void ConfigureClipboard(object activeX)
    {
        object settings = GetComProperty(activeX, "AdvancedSettings9")
            ?? throw new InvalidOperationException(UiText.RdpAdvanced);
        SetComProperty(settings, "RedirectClipboard", ShareClipboard);
        VerifyBooleanProperty(settings, "RedirectClipboard", ShareClipboard);
    }

    /// <summary>
    /// 在 RDP ActiveX 上配置并读回音频重定向模式。
    /// </summary>
    /// <param name="activeX">已创建的 RDP ActiveX 控件。</param>
    /// <param name="audioMode">目标音频输出模式。</param>
    private static void ConfigureAudioMode(object activeX, ChildSessionAudioMode audioMode)
    {
        object advancedSettings = GetComProperty(activeX, "AdvancedSettings9")
            ?? throw new InvalidOperationException(UiText.RdpAdvanced);
        SetComProperty(advancedSettings, "AudioRedirectionMode", (int)audioMode);
        VerifyIntegerProperty(advancedSettings, "AudioRedirectionMode", (int)audioMode);
    }

    /// <summary>
    /// 拒绝未定义的音频策略，避免将未知数值传入 RDP ActiveX。
    /// </summary>
    /// <param name="audioMode">需要检查的音频输出模式。</param>
    /// <exception cref="ArgumentOutOfRangeException">音频模式不受支持。</exception>
    private static void ValidateAudioMode(ChildSessionAudioMode audioMode)
    {
        if (audioMode is not ChildSessionAudioMode.DoNotPlay
            and not ChildSessionAudioMode.RedirectToThisComputer)
        {
            throw new ArgumentOutOfRangeException(nameof(audioMode), audioMode, UiText.AudioUnsupported);
        }
    }

    /// <summary>
    /// 将本次连接的账户、域和密码交给本机 RDP ActiveX，不写入应用配置。
    /// </summary>
    /// <param name="activeX">已经配置为本机子会话目标的 RDP 控件。</param>
    /// <param name="credentials">本次连接使用的受保护凭据。传空时移除上次显式提供的身份。</param>
    /// <exception cref="InvalidOperationException">ActiveX 不支持必要的凭据接口时抛出。</exception>
    private void ConfigureLogonCredentials(object activeX, WindowsChildSessionCredentials? credentials)
    {
        if (credentials is null)
        {
            if (!_rdpIdentityWasSet) return;
            // 登录事件中清理密码可能失败。直接连接前必须清理成功，避免复用控件时提交旧凭据。
            if (_rdpPasswordWasSet)
            {
                ((IMsRdpClientNonScriptable)activeX).ResetPassword();
                _rdpPasswordWasSet = false;
            }
            SetComProperty(activeX, "UserName", string.Empty);
            SetComProperty(activeX, "Domain", string.Empty);
            VerifyStringProperty(activeX, "UserName", string.Empty);
            VerifyStringProperty(activeX, "Domain", string.Empty);
            _rdpIdentityWasSet = false;
            return;
        }

        _rdpIdentityWasSet = true;
        SetComProperty(activeX, "UserName", credentials.UserName);
        SetComProperty(activeX, "Domain", credentials.Domain);

        // 用户名不是秘密；读回可确认 ActiveX 接受了这次登录目标。
        VerifyStringProperty(activeX, "UserName", credentials.UserName);
        VerifyStringProperty(activeX, "Domain", credentials.Domain);

        using System.Security.SecureString password = credentials.CopyPassword();
        IntPtr passwordBstr = Marshal.SecureStringToBSTR(password);
        try
        {
            IMsRdpClientNonScriptable nonScriptable = (IMsRdpClientNonScriptable)activeX;

            // 标记必须先于 COM 调用，以便即使调用抛错也尝试清理 ActiveX 内部状态。
            _rdpPasswordWasSet = true;
            nonScriptable.PutClearTextPassword(passwordBstr);
        }
        finally
        {
            Marshal.ZeroFreeBSTR(passwordBstr);
        }
    }

    /// <summary>
    /// 尽力清除 RDP ActiveX 内部保存的密码；事件回调中不传播 COM 清理异常。
    /// </summary>
    private void TryClearRdpPassword()
    {
        if (!_rdpPasswordWasSet || GetOcx() is not { } activeX)
        {
            return;
        }

        try
        {
            ((IMsRdpClientNonScriptable)activeX).ResetPassword();
            _rdpPasswordWasSet = false;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            // 连接收尾期间 COM 可能已经销毁；后续断开与控件释放仍会再次尝试清理。
        }
    }

    /// <summary>
    /// 读取控件报告的扩展断开原因；未创建控件或读取失败时返回 0，不传播事件回调中的异常。
    /// </summary>
    private int ReadExtendedDisconnectReason()
    {
        try
        {
            if (GetOcx() is not { } activeX) return 0;
            object? value = GetComProperty(activeX, "ExtendedDisconnectReason");
            return value is null ? 0 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is COMException or TargetInvocationException
            or InvalidCastException or FormatException or OverflowException or MissingMemberException
            or InvalidComObjectException or InvalidOperationException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 读取并核对 COM 文本属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">COM 属性名称。</param>
    /// <param name="expectedValue">预期文本值。</param>
    private static void VerifyStringProperty(object target, string propertyName, string expectedValue)
    {
        string? actualValue = Convert.ToString(
            GetComProperty(target, propertyName),
            System.Globalization.CultureInfo.InvariantCulture);

        if (!string.Equals(actualValue, expectedValue, StringComparison.OrdinalIgnoreCase))
        {
            // 宿主会记录异常文本，身份字段只指出失败的属性，不带入账户值。
            if (propertyName is "UserName" or "Domain")
                throw new InvalidOperationException(string.Format(UiText.SignInProperty, propertyName));
            throw new InvalidOperationException(
                string.Format(UiText.RdpStringMismatch, propertyName, actualValue, expectedValue));
        }
    }

    /// <summary>
    /// 读取并核对 COM 整数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">COM 属性名称。</param>
    /// <param name="expectedValue">预期整数值。</param>
    private static void VerifyIntegerProperty(object target, string propertyName, int expectedValue)
    {
        int actualValue = Convert.ToInt32(
            GetComProperty(target, propertyName),
            System.Globalization.CultureInfo.InvariantCulture);

        if (actualValue != expectedValue)
        {
            throw new InvalidOperationException(
                string.Format(UiText.RdpValueMismatch, propertyName, actualValue, expectedValue));
        }
    }

    /// <summary>
    /// 读取并核对 COM 布尔属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">COM 属性名称。</param>
    /// <param name="expectedValue">预期布尔值。</param>
    private static void VerifyBooleanProperty(object target, string propertyName, bool expectedValue)
    {
        bool actualValue = Convert.ToBoolean(
            GetComProperty(target, propertyName),
            System.Globalization.CultureInfo.InvariantCulture);

        if (actualValue != expectedValue)
        {
            throw new InvalidOperationException(
                string.Format(UiText.RdpValueMismatch, propertyName, actualValue, expectedValue));
        }
    }

    /// <summary>
    /// 通过 COM IDispatch 读取一个无参数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">属性名称。</param>
    /// <returns>COM 属性值。</returns>
    private static object? GetComProperty(object target, string propertyName)
    {
        return target.GetType().InvokeMember(
            propertyName,
            BindingFlags.GetProperty | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: null,
            modifiers: null,
            culture: System.Globalization.CultureInfo.InvariantCulture,
            namedParameters: null);
    }

    /// <summary>
    /// 通过 COM IDispatch 设置一个无参数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">属性名称。</param>
    /// <param name="value">需要写入的属性值。</param>
    private static void SetComProperty(object target, string propertyName, object value)
    {
        target.GetType().InvokeMember(
            propertyName,
            BindingFlags.SetProperty | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: [value],
            modifiers: null,
            culture: System.Globalization.CultureInfo.InvariantCulture,
            namedParameters: null);
    }

    /// <summary>
    /// 通过 COM IDispatch 调用一个无参数方法。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="methodName">方法名称。</param>
    private static void InvokeComMethod(object target, string methodName)
    {
        target.GetType().InvokeMember(
            methodName,
            BindingFlags.InvokeMethod | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: null,
            modifiers: null,
            culture: System.Globalization.CultureInfo.InvariantCulture,
            namedParameters: null);
    }

    /// <summary>
    /// 解开反射调用包装异常，保留最内层 COM 错误诊断。
    /// </summary>
    /// <param name="exception">反射或 COM 调用抛出的异常。</param>
    /// <returns>最内层 COM/反射异常。</returns>
    private static Exception UnwrapComException(Exception exception)
    {
        Exception current = exception;
        while (current is TargetInvocationException { InnerException: Exception innerException })
        {
            current = innerException;
        }

        return current;
    }
}
