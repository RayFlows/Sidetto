/*
 * 文件职责：将 IMsTscAxEvents 的连接通知转换为两种预览界面共用的本地活动日志。
 * 分级规则：按事件类型解释代码。Windows 登录进度可能为负数，未知通知保留原码供排查。
 */
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.LogLevel;

namespace Sidetto.App;

/// <summary>连接失败时一起交给首页的短提示和离线解答。不会根据翻译后的文字推断原因。</summary>
internal sealed record ConnectionProblem(string Summary, string Advice);

/// <summary>只保存提交当时的匿名分类。首次登录后来分配到会话号也不算重连。</summary>
internal readonly record struct ConnectionAttempt(long Id, bool Independent, bool? Administrator, bool Reconnect)
{
    /// <summary>与原始回调共用编号，便于在日志中找到同一轮请求。</summary>
    public override string ToString()
    {
        string account = !Independent ? UiText.DesktopAccount : Administrator == null ? UiText.OwnAccount :
            UiText.OwnAccount + " · " + (Administrator == true ? UiText.Administrator : UiText.StandardRole);
        return $"#{Id} · {account} · {(Reconnect ? UiText.Reconnect : UiText.Connect)}";
    }
}

internal static class RdpActivityLog
{
    /// <summary>仅在请求已经失败时汇总登录提示和终止事件。保留原始事件的分级，单看错误也能读到原因。</summary>
    internal static (ConnectionProblem Problem, string Detail) Failure(ConnectionSnapshot request,
        RdpPreviewNotice notice, bool wasReady, ConnectionAttempt attempt)
    {
        string terminal = Describe(notice).Message;
        if (wasReady) return (new(UiText.SessionInterrupted, UiText.FaqInterrupted), $"{UiText.SessionInterrupted} {terminal}");
        string stage = request.Phase switch
        {
            ConnectionPhase.SignedIn => UiText.WaitingForDesktopFailed,
            ConnectionPhase.Transport => UiText.WaitingForSignInFailed,
            _ => UiText.TransportNotEstablished
        };
        bool unlocking = attempt is { Independent: true, Administrator: false, Reconnect: true };
        var rights = new ConnectionProblem(UiText.HomeLogonDenied, unlocking ? UiText.FaqUnlock : UiText.FaqRights);
        var password = new ConnectionProblem(UiText.CheckCredentials, UiText.FaqPassword);
        if (request.LogonError is int code && LogonMessage(code) is { Level: Warning } login)
        {
            ConnectionProblem problem = code switch
            {
                _ when UnlockFailure.Denied(code) => rights,
                0 or unchecked((int)0xC000006A) or unchecked((int)0xC000006D) => password,
                2 or 3 => new(UiText.HomeFailure, UiText.FaqConnect),
                _ => new(login.Message, UiText.FaqLog)
            };
            return (problem, $"{stage} {DescribeLogon(code).Message} {terminal}");
        }
        ConnectionProblem home = notice.Kind == RdpPreviewEvent.FatalError ? new(UiText.HomeFailure, UiText.FaqConnect) : notice.Code switch
        {
            4 when attempt.Independent && !attempt.Reconnect => new(UiText.HomeSeparateClosed, UiText.FaqSeparate),
            2055 or 50331669 or 50331674 => password,
            3335 => new(UiText.AccountLocked, UiText.FaqLog),
            2823 => new(UiText.AccountDisabled, UiText.FaqLog),
            3847 or 4615 => new(UiText.MustChangePassword, UiText.FaqLog),
            4871 => rights,
            8455 => new(UiText.ManualSignIn, UiText.FaqPassword),
            _ => new(UiText.HomeFailure, UiText.FaqConnect)
        };
        return (home, $"{stage} {terminal}");
    }

    /// <summary>区分传输已连接、Windows 登录完成和终止原因，只解释微软为对应事件定义的值。</summary>
    internal static (string Message, LogLevel Level) Describe(RdpPreviewNotice notice) =>
        notice.Kind switch
        {
            RdpPreviewEvent.Connecting => (UiText.RdpConnecting, Info),
            RdpPreviewEvent.Connected => (UiText.RdpConnected, Info),
            RdpPreviewEvent.LoginComplete => (UiText.RdpSignedIn, Info),
            RdpPreviewEvent.LogonNotice => DescribeLogon(notice.Code),
            RdpPreviewEvent.Disconnected => (
                RdpErrorDescription.DescribeDisconnect(notice.Code, notice.ExtendedCode),
                DisconnectLevel(notice.Code)),
            RdpPreviewEvent.FatalError => (RdpErrorDescription.DescribeFatalError(notice.Code), Error),
            _ => (string.Format(UiText.RdpUnknown, notice.Kind, notice.Code), Warning),
        };

    /// <summary>正常断开保持 Info；已知错误为 Error；原因码 0 和未知代码保持 Warning。</summary>
    private static LogLevel DisconnectLevel(int code) => code switch
    {
        1 or 2 or 3 => Info,
        0 => Warning,
        _ when RdpErrorDescription.IsDisconnectError(code) => Error,
        _ => Warning,
    };

    /// <summary>按 OnLogonError 的定义区分登录进度、可交互的失败和未列出的通知，保留原码以便核对。</summary>
    private static (string Message, LogLevel Level) DescribeLogon(int code)
    {
        var (message, level) = LogonMessage(code);
        // 保留控件返回的有符号整数，同时让 Windows 事件中的 NTSTATUS 可以直接搜索。
        string status = code < -7 ? $"0x{code:X8} / {code}" : code.ToString();
        return (string.Format(UiText.SignInCode, message, status), level);
    }

    /// <summary>首页只显示可读说明，日志另附原码。</summary>
    private static (string Message, LogLevel Level) LogonMessage(int code) => code switch
    {
        -2 => (UiText.SignInContinuing, Info),
        -3 => (UiText.SignInEnding, Info),
        -4 => (UiText.ReconnectOptions, Info),
        -5 => (UiText.SessionConflict, Warning),
        -6 or -1 => (UiText.SignInDenied, Warning),
        -7 => (UiText.DisconnectDenied, Warning),
        1385 or unchecked((int)0xC000015B) => (UiText.LogonRightDenied, Warning),
        0 or unchecked((int)0xC000006A) or unchecked((int)0xC000006D) => (UiText.CheckCredentials, Warning),
        1 or unchecked((int)0xC0000224) => (UiText.MustChangePassword, Warning),
        unchecked((int)0xC000006E) => (UiText.SignInRestricted, Warning),
        unchecked((int)0xC0000064) => (UiText.AccountMissing, Warning),
        unchecked((int)0xC000006F) => (UiText.SignInHours, Warning),
        unchecked((int)0xC0000070) => (UiText.DeviceRestriction, Warning),
        unchecked((int)0xC0000071) => (UiText.MustChangePassword, Warning),
        unchecked((int)0xC0000072) => (UiText.AccountDisabled, Warning),
        unchecked((int)0xC0000193) => (UiText.AccountExpired, Warning),
        unchecked((int)0xC0000234) => (UiText.AccountLocked, Warning),
        unchecked((int)0xC000005E) => (UiText.NoLogonServers, Warning),
        unchecked((int)0xC0000061) => (UiText.SignInDenied, Warning),
        2 => (UiText.SignInFailed, Warning),
        3 => (UiText.SeeSignIn, Warning),
        _ => (UiText.SignInNotice, Info),
    };
}
