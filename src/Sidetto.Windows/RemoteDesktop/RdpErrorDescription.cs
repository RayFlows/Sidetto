/*
 * 文件职责：把 RDP 控件返回的断开、扩展断开和致命错误代码转换成具体的本地化说明，并保留原始代码。
 * 数据边界：只处理 Windows 定义的代码，不读取账户、凭据或用户输入。
 */
namespace Sidetto.Windows.RemoteDesktop;

/// <summary>将 RDP ActiveX 返回的原始代码转换为可操作的说明，并保留原始代码。</summary>
public static class RdpErrorDescription
{
    /// <summary>解释 OnDisconnected 的原因码，并追加可用的扩展原因。</summary>
    /// <param name="reason">OnDisconnected 的 discReason。</param>
    /// <param name="extendedReason">ExtendedDisconnectReason；未提供时为 0。</param>
    /// <returns>包含原始代码的完整说明。</returns>
    public static string DescribeDisconnect(int reason, int extendedReason = 0)
    {
        string message = reason switch
        {
            0 => string.Format(UiText.RdpDisconnectNoInfo, reason),
            1 => UiText.LocalDisconnect,
            2 => UiText.RemoteDisconnect,
            3 => UiText.ServerDisconnect,
            4 => string.Format(UiText.RdpLoginStageFailed, reason),
            260 or 516 or 520 or 1288 or 1540 => string.Format(UiText.RdpHostUnavailable, reason),
            262 or 518 or 774 => string.Format(UiText.RdpOutOfMemory, reason),
            264 => UiText.RdpTimeout,
            772 or 1028 or 2308 => string.Format(UiText.RdpSocketFailed, reason),
            776 or 2052 => string.Format(UiText.RdpInvalidAddress, reason),
            1030 or 1286 or 1542 or 2310 or 2566 or 2822 or 3078 or 3080 =>
                string.Format(UiText.RdpSecurityFailed, reason),
            1032 or 1544 => string.Format(UiText.RdpInternalError, reason),
            1796 => string.Format(UiText.RdpTimeoutOccurred, reason),
            1798 => string.Format(UiText.RdpCertificateError, reason),
            2055 or 50331669 or 50331674 => string.Format(UiText.RdpCredentialsRejected, reason),
            2056 or 2312 => string.Format(UiText.RdpLicensingFailed, reason),
            2823 => string.Format(UiText.RdpAccountDisabled, reason),
            2825 => string.Format(UiText.RdpNlaRequired, reason),
            3079 => string.Format(UiText.RdpAccountRestricted, reason),
            3335 => string.Format(UiText.RdpAccountLocked, reason),
            3590 => string.Format(UiText.RdpFipsRequired, reason),
            3591 => string.Format(UiText.RdpAccountExpired, reason),
            3847 => string.Format(UiText.RdpPasswordExpired, reason),
            4103 => string.Format(UiText.RdpLogonHoursRestricted, reason),
            4359 => string.Format(UiText.RdpWorkstationRestricted, reason),
            4615 => string.Format(UiText.RdpPasswordMustChange, reason),
            4871 => string.Format(UiText.RdpLogonTypeRestricted, reason),
            5639 or 5895 => string.Format(UiText.RdpDelegationPolicy, reason),
            6151 => string.Format(UiText.RdpNoAuthenticatingAuthority, reason),
            6919 => string.Format(UiText.RdpCertificateExpired, reason),
            7175 or 8711 => string.Format(UiText.RdpSmartCardFailed, reason),
            8455 => UiText.ManualSignIn,
            50331671 => string.Format(UiText.RdpSecurityPackageError, reason),
            _ => string.Format(UiText.RdpDisconnected, reason),
        };
        if (extendedReason == 0) return message;
        return DescribeExtendedReason(extendedReason) is { } extended
            ? message + " " + string.Format(UiText.RdpExtendedDetail, extended, extendedReason)
            : message + " " + string.Format(UiText.RdpExtendedUnknown, extendedReason);
    }

    /// <summary>解释 ExtendedDisconnectReason 的扩展原因码。</summary>
    /// <param name="code">扩展原因码。</param>
    /// <returns>扩展原因的说明；未识别时返回 null。</returns>
    public static string? DescribeExtendedReason(int code) => code switch
    {
        1 => UiText.RdpExtendedAppDisconnect,
        2 => UiText.RdpExtendedAppLogoff,
        3 => UiText.RdpExtendedIdleTimeout,
        4 => UiText.RdpExtendedLogonTimeout,
        5 => UiText.RdpExtendedReplaced,
        6 => UiText.RdpExtendedOutOfMemory,
        7 => UiText.RdpExtendedDenied,
        8 => UiText.RdpExtendedDeniedFips,
        9 => UiText.RdpExtendedInsufficientPrivileges,
        10 => UiText.RdpExtendedFreshCreds,
        11 => UiText.RdpExtendedUserDisconnect,
        12 => UiText.RdpExtendedLogoffByUser,
        >= 256 and <= 267 => UiText.RdpExtendedLicenseFailed,
        768 => UiText.RdpExtendedInvalidCredentials,
        _ => null,
    };

    /// <summary>解释 OnFatalError 的错误码。</summary>
    /// <param name="error">OnFatalError 原始错误码。</param>
    /// <returns>包含原始错误码的完整说明。</returns>
    public static string DescribeFatalError(int error)
    {
        string reason = error switch
        {
            0 => UiText.RdpFatalUnknown,
            1 or 4 or 5 or 6 => UiText.RdpFatalInternal,
            2 => UiText.RdpFatalOutOfMemory,
            3 => UiText.RdpFatalWindow,
            7 => UiText.RdpFatalUnrecoverable,
            100 => UiText.RdpFatalWinsock,
            _ => UiText.RdpFatalUnknown,
        };
        return string.Format(UiText.RdpFatal, reason, error);
    }

    /// <summary>组合连接核验失败时的断开原因、扩展原因和致命错误。</summary>
    /// <param name="disconnectReason">断开原因码；没有收到时为 null。</param>
    /// <param name="extendedReason">扩展断开原因；未提供时为 null。</param>
    /// <param name="fatalError">致命错误码；没有收到时为 null。</param>
    /// <returns>可直接显示给用户的完整错误说明。</returns>
    public static string DescribeConnectionLost(int? disconnectReason, int? extendedReason, int? fatalError)
    {
        string detail = disconnectReason is int reason
            ? DescribeDisconnect(reason, extendedReason ?? 0)
            : UiText.RdpDisconnectedNoReason;
        if (fatalError is int fatal) detail += " " + DescribeFatalError(fatal);
        return string.Format(UiText.ConnectionLost, detail);
    }

    /// <summary>判断断开原因码是否属于已知错误，用于活动日志分级。</summary>
    /// <param name="reason">OnDisconnected 的 discReason。</param>
    /// <returns>已知错误返回 true；正常断开或未知代码返回 false。</returns>
    public static bool IsDisconnectError(int reason) => reason switch
    {
        0 or 1 or 2 or 3 => false,
        4 or 260 or 516 or 520 or 1288 or 1540 or 262 or 518 or 774 or 264 or 772 or 1028 or 2308
            or 776 or 2052 or 1030 or 1286 or 1542 or 2310 or 2566 or 2822 or 3078 or 3080 or 1032 or 1544
            or 1796 or 1798 or 2055 or 50331669 or 50331674 or 2056 or 2312 or 2823 or 2825 or 3079 or 3335
            or 3590 or 3591 or 3847 or 4103 or 4359 or 4615 or 4871 or 5639 or 5895 or 6151 or 6919 or 7175
            or 8711 or 8455 or 50331671 => true,
        _ => false,
    };
}
