// 文件职责：在独立账户登记锁内按 SID 调整远程桌面用户组，用受保护的登记记录本应用实际添加的成员。
using System.Security.Principal;
using Microsoft.Win32;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal sealed partial class WindowsLocalAccounts
{
    private static readonly Lazy<string> RemoteUsers = new(() => Group(WellKnownSidType.BuiltinRemoteDesktopUsersSid));

    /// <summary>授权登记同时绑定主桌面和标准账户，不从用户可写的偏好获取。</summary>
    private string RemoteLogonKey(LoginAccount account) => $"RemoteLogon.{Desktop.Sid}.{account.Sid}";

    /// <summary>查询时不改变任何组成员关系。</summary>
    public RemoteLogonState ReadRemoteLogon(LoginAccount account) => RemoteLogon(account, null, null);

    /// <summary>仅变更用户明确确认的那一个账户，不启用远程桌面、不写入登录策略。</summary>
    public RemoteLogonState SetRemoteLogon(LoginAccount account, SessionId? expectedChild, bool enabled) =>
        RemoteLogon(account, expectedChild, enabled);

    /// <summary>持锁期间使用独立的会话快照。提交前、写入后分别复核当前令牌、账户类型和子会话归属。</summary>
    private RemoteLogonState RemoteLogon(LoginAccount account, SessionId? expectedChild, bool? enabled)
    {
        try
        {
            return WithRegistration(accounts =>
            {
                if (!accounts.Contains(account) || account.Domain != Environment.MachineName || account.Sid == Desktop.Sid)
                    throw new InvalidOperationException(UiText.LocalChanged);
                string marker = CreationMarker(account);
                string name = RemoteLogonKey(account);
                var inspector = new WindowsSessionInspector();
                using var key = Registry.LocalMachine.OpenSubKey(Registration, writable: true)
                    ?? throw new InvalidOperationException(UiText.LocalChanged);
                var grant = new RemoteLogonGrant(
                    verify: () =>
                    {
                        if (CurrentIdentity() != Desktop || CreationMarker(account) != marker)
                            throw new InvalidOperationException(UiText.LocalChanged);
                        RemoteLogonGrant.RequireStandard(this, inspector, account, expectedChild, enabled.HasValue);
                    },
                    inGroup: includeIndirect => InGroup(account, RemoteUsers.Value, includeIndirect),
                    marked: () => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string == marker,
                    mark: added =>
                    {
                        if (added) key.SetValue(name, marker, RegistryValueKind.String);
                        else key.DeleteValue(name, throwOnMissingValue: false);
                    },
                    update: add => UpdateGroup(account, RemoteUsers.Value, add));
                return enabled.HasValue ? grant.Set(enabled.Value) : grant.Read();
            });
        }
        catch (Exception ex) when (ex is not InvalidOperationException &&
            (AccountCleanup.Recoverable(ex) || ex is IdentityNotMappedException))
        {
            throw new InvalidOperationException(UiText.RemoteLogonUnavailable, ex);
        }
    }
}
