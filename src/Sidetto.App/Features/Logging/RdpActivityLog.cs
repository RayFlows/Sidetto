/*
 * 文件职责：将 IMsTscAxEvents 的连接通知转换为两种预览界面共用的本地活动日志。
 * 分级规则：按事件类型解释代码。Windows 登录进度可能为负数，未知通知保留原码供排查。
 */
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.LogLevel;

namespace Sidetto.App;

internal static class RdpActivityLog
{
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
    private static (string, LogLevel) DescribeLogon(int code)
    {
        var (message, level) = code switch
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
        return (string.Format(UiText.SignInCode, message, code), level);
    }
}
