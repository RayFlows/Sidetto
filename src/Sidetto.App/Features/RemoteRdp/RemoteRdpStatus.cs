// 文件职责：解释远程桌面的 Windows 事件码。只展示预定义的说明和数字，不显示异常正文或用户输入。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal readonly record struct RemoteRdpStatus(string Message, bool Error = false)
{
    /// <summary>区分客户端选项与实际传输能力。Windows 不一定能报告远端的单向限制。</summary>
    internal static RemoteRdpStatus SignedIn(RemoteRdpProfile profile, bool? clipboard)
    {
        string hint = !profile.ShareClipboard ? UiText.RemoteRdpClipboardOff :
            clipboard == false ? UiText.RemoteRdpClipboardBlocked : UiText.RemoteRdpClipboardRequested;
        string mouse = profile.RelativeMouseMode ? $" · {UiText.RemoteRdpMouse}" : "";
        return new($"{UiText.Connected}{mouse} · {hint}");
    }

    /// <summary>登录通知的 0 是凭据被拒，负数也可能只是进度。沿用已有的 Windows 登录码说明。</summary>
    internal static RemoteRdpStatus Logon(int code)
    {
        string? reason = SecurityError(code) ?? code switch
        {
            0 or 1326 or unchecked((int)0xC000006A) or unchecked((int)0xC000006D) => UiText.RemoteRdpCredentials,
            _ => null
        };
        if (reason != null) return WithCode(reason, code);
        var (message, level) = RdpActivityLog.Describe(new(RdpPreviewEvent.LogonNotice, code));
        return new(message, level != LogLevel.Info);
    }

    /// <summary>处理控件同步异常。COM 包装异常可带目标和身份，仅读取底层 HRESULT。</summary>
    internal static RemoteRdpStatus ControlFailure(Exception exception, bool disconnecting = false)
    {
        int code = exception.GetBaseException().HResult;
        string hint = disconnecting ? UiText.RemoteRdpDisconnectFailed :
            exception is RemoteRdpInputException input ? input.Message : UiText.RemoteRdpSetupFailed;
        return WithCode(SecurityError(code) ?? hint, code);
    }

    /// <summary>合并主原因与扩展原因。笼统的断开通知不得覆盖先到的登录失败。</summary>
    internal static RemoteRdpStatus Ended(RdpPreviewNotice notice, RemoteRdpStatus? logon, bool authenticationWarning)
    {
        int code = notice.Code;
        if (notice.Kind == RdpPreviewEvent.FatalError)
            return SecurityError(code) is { } fatal ? WithCode(fatal, code) :
                logon ?? new(RdpErrorDescription.DescribeFatalError(code), true);

        string? reason = SecurityError(code) ?? code switch
        {
            260 or 264 or 516 or 520 or 772 or 776 or 1028 or 1288 or 1540 or 1796 or 2052 or 2308 or 2564 =>
                UiText.RemoteRdpNetwork,
            2055 or 2567 or 50331669 or 50331674 => UiText.RemoteRdpCredentials,
            2825 or 3848 or 5639 or 5895 or 6151 => UiText.RemoteRdpNla,
            1798 or 2311 or 6919 => UiText.RemoteRdpCertificate,
            _ => null
        };
        int extended = notice.ExtendedCode;
        if (extended is 10 or 768) reason = UiText.RemoteRdpCredentials;
        if (extended == 9) reason = UiText.LogonRightDenied;
        if (reason == null && logon.HasValue && code is 0 or 1 or 2 or 3 or 4)
            reason = logon.Value.Message;
        if (reason == null && authenticationWarning && code is 0 or 1 or 2 or 3 or 4)
            reason = UiText.RemoteRdpWarning;

        // 账户限制等通用原因沿用系统控件的说明，避免在远程失败时指引用户开启本机服务。
        if (reason == null && RdpErrorDescription.IsDisconnectError(code) && code is not (3590 or 8455))
            return new(RdpErrorDescription.DescribeDisconnect(code, extended), true);
        bool normal = reason == null && code is 1 or 2 or 3 && extended is 0 or 1 or 2 or 11 or 12;
        string message = normal ? UiText.Disconnected : WithCode(reason ?? UiText.RemoteRdpFailure, code).Message;
        if (extended != 0)
            message += " " + (RdpErrorDescription.DescribeExtendedReason(extended) is { } detail
                ? string.Format(UiText.RdpExtendedDetail, detail, extended)
                : string.Format(UiText.RdpExtendedUnknown, extended));
        return new(message, !normal);
    }

    /// <summary>处理身份验证、证书及网络接口直接返回的 HRESULT，与低位的 ActiveX 事件编号分开。</summary>
    private static string? SecurityError(int code) => unchecked((uint)code) switch
    {
        0x8007052E or 0x8009030C => UiText.RemoteRdpCredentials,
        0x80090302 or 0x8009030E or 0x80090311 or 0x8009035E or 0x8009035F => UiText.RemoteRdpNla,
        0x80090325 or 0x80090327 or 0x80090328 or >= 0x800B0101 and <= 0x800B0114 => UiText.RemoteRdpCertificate,
        0x8007274C or 0x8007274D or 0x80072751 or 0x80072AF9 => UiText.RemoteRdpNetwork,
        _ => null
    };

    /// <summary>保留 Windows 事件号，负数按 HRESULT 或 NTSTATUS 常用的十六进制显示。</summary>
    private static RemoteRdpStatus WithCode(string message, int code) =>
        new(string.Format(UiText.RemoteRdpCode, message, code < 0 ? $"0x{code:X8}" : code.ToString()), true);
}
