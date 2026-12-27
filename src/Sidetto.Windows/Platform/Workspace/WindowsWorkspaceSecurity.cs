// 文件职责：基于 Windows 安全描述符评估工作区访问权限，并维护幂等的目录/配置文件 ACL。
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Sidetto.Windows.Platform.Workspace;

internal sealed class WindowsWorkspaceSecurity : IWorkspaceSecurityPlatform
{
    // Read+Write+Execute+Delete，与 FileSystemRights.Modify / icacls (M) 的 0x301BF 一致。
    private const uint ModifyMask = 0x000301BF;
    private const uint TraverseMask = 0x000000A0; // FILE_TRAVERSE | FILE_READ_ATTRIBUTES
    private const uint ReadControl = 0x00020000;
    private const uint WriteDac = 0x00040000;
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private static readonly SecurityIdentifier AuthenticatedUsers = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier Interactive = new(WellKnownSidType.InteractiveSid, null);
    private static readonly SecurityIdentifier LocalLogon = new(WellKnownSidType.LocalSid, null);
    private static readonly SecurityIdentifier ConsoleLogon = new("S-1-2-1");
    private const FileSystemRights ModifyRights = (FileSystemRights)ModifyMask;
    private const InheritanceFlags InheritAll = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    public WorkspaceSecurityCheck Check(string directory, string? sid, string? accountName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return new(false, UiText.WorkspaceMissing);
        try
        {
            if (sid != null)
                return CheckSid(directory, sid, accountName);

            return RunAsOrdinary(() =>
            {
                var result = CheckCurrentToken(directory);
                if (result.Allowed) return ProbeDirectory(directory);
                return result;
            });
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or IOException or ArgumentException)
        {
            return new(false, string.Format(UiText.WorkspaceAccessUnknown, accountName ?? UiText.CurrentUser, ex.Message));
        }
    }

    public void EnsureDirectoryAcl(string directory, IReadOnlyList<string> sids)
    {
        Directory.CreateDirectory(directory);
        if (sids.Count == 0) return;
        GrantModify(directory, sids);
    }

    public void GrantModify(string directory, IReadOnlyList<string> sids)
    {
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl(AccessControlSections.Access);
        bool changed = false;
        foreach (string text in sids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sid = ParseSid(text);
            var explicitRules = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => rule.IdentityReference is SecurityIdentifier identity && identity.Equals(sid))
                .ToArray();
            if (explicitRules.Any(rule => rule.AccessControlType == AccessControlType.Deny))
                throw new InvalidOperationException(string.Format(UiText.WorkspaceDenyAceConflict, sid.Value));
            bool already = explicitRules.Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                ((uint)rule.FileSystemRights & ModifyMask) == ModifyMask &&
                (rule.InheritanceFlags & InheritAll) == InheritAll);
            if (already) continue;
            security.AddAccessRule(new FileSystemAccessRule(sid, ModifyRights, InheritAll,
                PropagationFlags.None, AccessControlType.Allow));
            changed = true;
        }
        if (changed) info.SetAccessControl(security);
    }

    public void RemoveExplicitSid(string directory, string sid)
    {
        if (!Directory.Exists(directory) || string.IsNullOrWhiteSpace(sid)) return;
        var identity = ParseSid(sid);
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl(AccessControlSections.Access);
        var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference is SecurityIdentifier ruleSid && ruleSid.Equals(identity))
            .ToArray();
        if (rules.Length == 0) return;
        foreach (var rule in rules) security.RemoveAccessRuleSpecific(rule);
        info.SetAccessControl(security);
    }

    public void ProtectMetadata(string metadataDirectory, string? configFile)
    {
        if (Directory.Exists(metadataDirectory))
        {
            var info = new DirectoryInfo(metadataDirectory);
            var security = new DirectorySecurity();
            try { security.SetOwner(Administrators); }
            catch (Exception ex) when (ex is PrivilegeNotHeldException or UnauthorizedAccessException) { /* 无特权时保留原所有者。 */ }
            security.SetAccessRuleProtection(true, false);
            foreach (var writer in new[] { SystemAccount, Administrators })
                security.AddAccessRule(new FileSystemAccessRule(writer, FileSystemRights.FullControl, InheritAll,
                    PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, InheritAll,
                PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        if (!string.IsNullOrWhiteSpace(configFile) && File.Exists(configFile))
            ApplyProtectedFileAcl(configFile);
    }

    public void ApplyProtectedFileAcl(string filePath)
    {
        if (!File.Exists(filePath)) return;
        var info = new FileInfo(filePath);
        var security = new FileSecurity();
        try { security.SetOwner(Administrators); }
        catch (Exception ex) when (ex is PrivilegeNotHeldException or UnauthorizedAccessException) { /* 无特权时保留原所有者。 */ }
        security.SetAccessRuleProtection(true, false);
        foreach (var writer in new[] { SystemAccount, Administrators })
            security.AddAccessRule(new FileSystemAccessRule(writer, FileSystemRights.FullControl,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static WorkspaceSecurityCheck CheckSid(string directory, string sidText, string? accountName)
    {
        var sid = ParseSid(sidText);
        var sids = AccountSids(sid);
        if (!TryCheckAncestors(directory, (path, security, owner) =>
            EvaluateAcl(security, owner, sids, TraverseMask), out string? ancestorReason))
            return new(false, string.Format(UiText.WorkspaceAncestorAccessDenied, accountName ?? sidText, ancestorReason));

        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return EvaluateAcl(security, owner, sids, ModifyMask);
    }

    private static bool TryCheckAncestors(string directory, Func<string, DirectorySecurity, SecurityIdentifier?, WorkspaceSecurityCheck> check,
        out string? reason)
    {
        reason = null;
        string current = WorkspacePathsForPlatform.Normalize(directory);
        string? parent = Path.GetDirectoryName(current);
        while (!string.IsNullOrEmpty(parent))
        {
            if (Directory.Exists(parent))
            {
                var info = new DirectoryInfo(parent);
                var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
                var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                var result = check(parent, security, owner);
                if (!result.Allowed)
                {
                    reason = $"{parent}: {result.Reason}";
                    return false;
                }
            }
            string? next = Path.GetDirectoryName(parent);
            if (next == parent) break;
            parent = next;
        }
        return true;
    }

    /// <summary>按 ACL 顺序计算指定 SID 及其本地组的有效权限；不调用 LogonUser，不依赖受限的 Authz 特权。</summary>
    private static WorkspaceSecurityCheck EvaluateAcl(DirectorySecurity security, SecurityIdentifier? owner,
        IReadOnlySet<SecurityIdentifier> sids, uint desired)
    {
        uint remaining = desired;
        uint granted = 0;
        if (owner != null && sids.Contains(owner))
        {
            granted |= ReadControl | WriteDac;
            remaining &= ~granted;
        }
        if (remaining == 0) return new(true, null);

        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .OrderBy(rule => rule.IsInherited ? 1 : 0)
            .ToArray();
        foreach (var rule in rules)
        {
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            if (rule.IdentityReference is not SecurityIdentifier trustee || !sids.Contains(trustee)) continue;
            uint mask = MapRights((uint)rule.FileSystemRights);
            if (rule.AccessControlType == AccessControlType.Deny)
            {
                remaining &= ~mask;
                granted &= ~mask;
            }
            else
            {
                granted |= mask;
                remaining &= ~mask;
            }
            if (remaining == 0) break;
        }
        return remaining == 0 && (granted & desired) == desired
            ? new(true, null)
            : new(false, UiText.WorkspaceAccessDenied);
    }

    private static uint MapRights(uint rights)
    {
        uint mapped = rights & 0x0FFFFFFF;
        if ((rights & 0x80000000) != 0) mapped |= 0x00120089; // GENERIC_READ
        if ((rights & 0x40000000) != 0) mapped |= 0x00120116; // GENERIC_WRITE
        if ((rights & 0x20000000) != 0) mapped |= 0x001200A0; // GENERIC_EXECUTE
        if ((rights & 0x10000000) != 0) mapped |= 0x001F01FF; // GENERIC_ALL
        return mapped;
    }

    /// <summary>本地账户的交互式登录令牌常见组：Everyone、Authenticated Users、Users 和本地组成员。</summary>
    private static HashSet<SecurityIdentifier> AccountSids(SecurityIdentifier sid)
    {
        var set = new HashSet<SecurityIdentifier> { sid, Everyone, AuthenticatedUsers, Interactive, LocalLogon, ConsoleLogon };
        string accountName;
        try { accountName = sid.Translate(typeof(NTAccount)).Value.Split('\\').Last(); }
        catch (Exception ex) when (ex is IdentityNotMappedException or System.Security.SecurityException)
        { return set; }
        int error = NetUserGetLocalGroups(0, accountName, 0, 1, out nint data, -1, out int count, out _);
        if (error != 0) return set;
        try
        {
            for (int i = 0; i < count; i++)
            {
                string? group = Marshal.PtrToStringUni(Marshal.ReadIntPtr(data, i * IntPtr.Size));
                if (string.IsNullOrWhiteSpace(group)) continue;
                foreach (string candidate in new[] { group, $@"{Environment.MachineName}\{group}", $@"BUILTIN\{group}" })
                {
                    try
                    {
                        var identity = new NTAccount(candidate).Translate(typeof(SecurityIdentifier)) as SecurityIdentifier;
                        if (identity != null)
                        {
                            set.Add(identity);
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is IdentityNotMappedException or System.Security.SecurityException
                        or Win32Exception)
                    { /* 尝试下一种组名形式。 */ }
                }
            }
        }
        finally { NetApiBufferFree(data); }
        return set;
    }

    private static WorkspaceSecurityCheck CheckCurrentToken(string directory)
    {
        if (!TryCheckAncestors(directory, (_, security, owner) =>
            TokenCheck(security, owner, null, TraverseMask), out string? ancestorReason))
            return new(false, string.Format(UiText.WorkspaceAncestorAccessDenied, UiText.CurrentUser, ancestorReason));

        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return TokenCheck(security, owner, null, ModifyMask);
    }

    private static WorkspaceSecurityCheck TokenCheck(DirectorySecurity security, SecurityIdentifier? owner, string? _, uint desired)
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        string? userSid = identity.User?.Value;
        if (!DuplicateToken(identity.AccessToken, 1, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        {
            uint effective = desired;
            if (owner != null && userSid != null && string.Equals(owner.Value, userSid, StringComparison.OrdinalIgnoreCase))
                effective &= ~(ReadControl | WriteDac);
            byte[] descriptor = security.GetSecurityDescriptorBinaryForm();
            var mapping = new GenericMapping { Read = 0x120089, Write = 0x120116, Execute = 0x1200A0, All = 0x1F01FF };
            byte[] privileges = new byte[64];
            uint length = (uint)privileges.Length;
            if (!AccessCheck(descriptor, token, effective, ref mapping, privileges, ref length, out uint granted, out bool status))
                return new(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
            if (!status) return new(false, UiText.WorkspaceAccessDenied);
            return (granted & effective) == effective ? new(true, null) : new(false, UiText.WorkspaceAccessDenied);
        }
    }

    private static WorkspaceSecurityCheck ProbeDirectory(string directory)
    {
        string probe = Path.Combine(directory, ".sidetto-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            { }
            return new(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(false, string.Format(UiText.WorkspaceAccessUnknown, UiText.CurrentUser, ex.Message));
        }
        finally
        {
            try { if (File.Exists(probe)) File.Delete(probe); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 探针清理失败不影响已得到的结论。 */ }
        }
    }

    private static T RunAsOrdinary<T>(Func<T> action)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return action();
        using var token = CreatePersonalToken(identity);
        return WindowsIdentity.RunImpersonated(token, action);
    }

    private static SafeAccessTokenHandle CreatePersonalToken(WindowsIdentity identity)
    {
        const uint machineScope = 1, normalUser = 0x20000, openLevel = 1;
        if (!SaferCreateLevel(machineScope, normalUser, openLevel, out var level, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!SaferComputeTokenFromLevel(level, identity.AccessToken, out var token, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                SetMediumIntegrity(token);
                WindowsIdentity.RunImpersonated(token, () =>
                {
                    using var effective = WindowsIdentity.GetCurrent();
                    if (effective.User != identity.User || new WindowsPrincipal(effective).IsInRole(WindowsBuiltInRole.Administrator))
                        throw new UnauthorizedAccessException(UiText.UserAccessError);
                });
                return token;
            }
            catch { token.Dispose(); throw; }
        }
        finally { SaferCloseLevel(level); }
    }

    private static void SetMediumIntegrity(SafeAccessTokenHandle token)
    {
        var sid = new SecurityIdentifier(WellKnownSidType.WinMediumLabelSid, null);
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var label = new MandatoryLabel { Sid = pinned.AddrOfPinnedObject(), Attributes = 0x20 };
            if (!SetTokenInformation(token, 25, ref label, Marshal.SizeOf<MandatoryLabel>() + bytes.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { pinned.Free(); }
    }

    private static SecurityIdentifier ParseSid(string value)
    {
        try { return new SecurityIdentifier(value); }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException)
        { throw new InvalidOperationException(UiText.LocalChanged, ex); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MandatoryLabel { internal nint Sid; internal uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GenericMapping { internal uint Read, Write, Execute, All; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AccessCheck(byte[] descriptor, SafeAccessTokenHandle token, uint desired, ref GenericMapping mapping,
        [Out] byte[] privileges, ref uint length, out uint granted, out bool status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateToken(SafeAccessTokenHandle existing, int level, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SaferCreateLevel(uint scope, uint level, uint flags, out nint handle, nint reserved);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SaferComputeTokenFromLevel(nint level, SafeAccessTokenHandle original,
        out SafeAccessTokenHandle token, uint flags, nint reserved);

    [DllImport("advapi32.dll")]
    private static extern bool SaferCloseLevel(nint level);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        ref MandatoryLabel label, int length);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetUserGetLocalGroups(nint server, string user, int level, int flags,
        out nint data, int prefMaxLength, out int entriesRead, out int totalEntries);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint data);
}

internal static class WorkspacePathsForPlatform
{
    internal static string Normalize(string path)
    {
        string full = Path.GetFullPath(path.Trim());
        string root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }
}
