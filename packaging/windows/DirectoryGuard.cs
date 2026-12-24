// 文件职责：在向导选目录和提交前检查全机安装位置。仅新建程序目录，不改已有目录权限。
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

internal sealed class DirectoryGuard
{
    private const string Admin = "S-1-5-32-544", Users = "S-1-5-32-545", SystemSid = "S-1-5-18";
    private const string Installer = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const string Everyone = "S-1-1-0", Authenticated = "S-1-5-11", OwnerRights = "S-1-3-4";
    internal const int EditableParent = 3, CannotOpen = 6, ReplaceableParent = 7;
    internal const string ApprovalValue = "SidettoParentApproval";
    private readonly StringBuilder parents = new StringBuilder();
    private int warning;

#if !NET
    /// <summary>向导只收到需要确认的摘要，不输出用户、路径或权限明细。建目录前再次核对选择。</summary>
    private static int Main(string[] args)
    {
        if (args.Length != 4 || (args[0] != "check" && args[0] != "prepare")) return 1;
        var guard = new DirectoryGuard();
        int result = guard.Check(args[2], args[1], args[3], args[0] == "prepare");
        if (result == EditableParent || result == ReplaceableParent) Console.WriteLine(guard.Approval(args[2]));
        return result;
    }
#endif

    /// <summary>更新、修复和换目录清理时，只有原全机登记中的确认能用于原目录。</summary>
    internal static int CheckInstalled(string location, string approval)
    {
        return new DirectoryGuard().Check(location, "installed", approval, false);
    }

    /// <summary>摘要绑定目标和每个有风险的上级目录。安装器新建的受保护子目录不会让原确认失效。</summary>
    internal string Approval(string location)
    {
        if (warning == 0) return "";
        string data = location.TrimEnd('\\').ToUpperInvariant() + "\n" + parents;
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(data))).Replace("-", "");
    }

    /// <summary>上级权限只作提示，仍要查完后续路径、安装目录和文件。其他错误不能用确认来放行。</summary>
    internal int InspectAccess(string path, FileSystemSecurity access, bool application, bool volumeRoot = false)
    {
        int result = CheckAccess(access, application, volumeRoot);
        if (application || (result != EditableParent && result != ReplaceableParent)) return result;
        warning = Math.Max(warning, result);
        parents.Append(path.ToUpperInvariant()).Append('|').Append(result).Append('|')
            .Append(access.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access)).Append('\n');
        return 0;
    }

    /// <summary>仅在路径和上级权限都相同时沿用已确认的选择。</summary>
    internal int PendingWarning(string path, string approval)
    {
        return warning != 0 && Approval(path) != approval ? warning : 0;
    }

    /// <summary>返回 0 表示可用。访问受限、链接和程序文件可写等问题优先于上级权限提示。</summary>
    private int Check(string location, string action, string approval, bool prepare)
    {
        try
        {
            if (action != "new" && action != "installed") return 1;
            string path = location.TrimEnd('\\');
            if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
                path != Path.GetFullPath(path) || new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed) return 1;
            if (Personal(path)) return 2;
            string current = path.Substring(0, 3);
            int result = CheckEntry(new DirectoryInfo(current), false, true);
            if (result != 0) return result;
            foreach (string part in path.Substring(3).Split('\\'))
            {
                if (part.Length == 0 || part.TrimEnd(' ', '.') != part || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return 1;
                current = Path.Combine(current, part);
                if (!Directory.Exists(current))
                {
                    if (File.Exists(current)) return 1;
                    if (!prepare) continue;
#if NET
                    return 1;
#else
                    result = PendingWarning(path, approval);
                    if (result != 0) return result;
                    Directory.CreateDirectory(current, NewDirectory());
#endif
                }
                result = CheckEntry(new DirectoryInfo(current), current == path);
                if (result != 0) return result;
            }
            if (!Directory.Exists(path)) return PendingWarning(path, approval);
            if (action == "new")
                return Directory.GetFileSystemEntries(path).Length == 0 ? PendingWarning(path, approval) : 4;
            // 固定负载只有两个子目录及字体子目录，更新时逐层核对，不能经链接写到别处。
            foreach (string folder in new[] { "", "Artwork", @"Artwork\Fonts", "Licenses" })
            {
                string directory = Path.Combine(path, folder);
                if (!Directory.Exists(directory)) continue;
                var info = new DirectoryInfo(directory);
                if (folder != "")
                {
                    result = CheckEntry(info, true);
                    if (result != 0) return result;
                }
                foreach (var file in info.GetFiles())
                {
                    result = CheckEntry(file, true);
                    if (result != 0) return result;
                }
            }
            return PendingWarning(path, approval);
        }
        catch (Exception) { return 1; }
    }

    /// <summary>按路径分段比较，包含迁移到其他磁盘的 Windows 用户配置文件。</summary>
    private static bool Inside(string path, object root)
    {
        var value = root as string;
        return !string.IsNullOrEmpty(value) && (path + "\\").StartsWith(
            Path.GetFullPath(value).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>检查系统登记的用户目录和常见重定向的个人文件夹。</summary>
    private static bool Personal(string path)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory })
            if (Inside(path, Environment.GetFolderPath(folder))) return true;
        using (var profiles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
        {
            if (profiles == null || Inside(path, profiles.GetValue("ProfilesDirectory") ?? "")) return true;
            foreach (string name in profiles.GetSubKeyNames())
                using (var profile = profiles.OpenSubKey(name))
                    if (profile != null && Inside(path, profile.GetValue("ProfileImagePath") ?? "")) return true;
        }
        return false;
    }

    /// <summary>先排除链接，再读取这一层自身的权限。上级目录不需要能列出其他文件。</summary>
    private int CheckEntry(FileSystemInfo entry, bool application, bool volumeRoot = false)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) return 5;
        FileSystemSecurity access = entry is DirectoryInfo ? (FileSystemSecurity)((DirectoryInfo)entry).GetAccessControl() : ((FileInfo)entry).GetAccessControl();
        return InspectAccess(entry.FullName, access, application, volumeRoot);
    }

    /// <summary>将通用权限展开为文件系统权限，避免遗漏未展开的完全控制或写入许可。</summary>
    private static FileSystemRights Expand(FileSystemRights rights)
    {
        uint mask = unchecked((uint)rights);
        if ((mask & 0x10000000) != 0) return FileSystemRights.FullControl;
        if ((mask & 0x80000000) != 0) rights |= FileSystemRights.Read;
        if ((mask & 0x40000000) != 0) rights |= FileSystemRights.Write | FileSystemRights.ReadPermissions;
        if ((mask & 0x20000000) != 0) rights |= FileSystemRights.ExecuteFile | FileSystemRights.ReadAttributes | FileSystemRights.ReadPermissions;
        return rights;
    }

    /// <summary>只要求能够逐层进入上级目录。能在旁边新建文件不等于能改名这一层或移除下一层。</summary>
    internal static int CheckAccess(FileSystemSecurity access, bool application, bool volumeRoot = false)
    {
        var identity = access.GetOwner(typeof(SecurityIdentifier));
        if (identity == null) return 1;
        string owner = identity.Value;
        bool protectedOwner = owner == Admin || owner == SystemSid || owner == Installer;
        var required = application ? FileSystemRights.ReadAndExecute : FileSystemRights.Traverse;
        var replace = FileSystemRights.DeleteSubdirectoriesAndFiles;
        if (!volumeRoot) replace |= FileSystemRights.Delete;
        FileSystemRights shared = 0, untrusted = 0;
        var denied = new Dictionary<string, FileSystemRights>();
        foreach (FileSystemAccessRule rule in access.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            string who = rule.IdentityReference.Value;
            // 有适用于当前对象的 OWNER RIGHTS 时，所有者不再隐含拥有更改权限的权利。
            if (who == OwnerRights) protectedOwner = true;
            if (who == Admin || who == SystemSid || who == Installer) continue;
            var rights = Expand(rule.FileSystemRights);
            FileSystemRights blocked;
            denied.TryGetValue(who, out blocked);
            if (rule.AccessControlType == AccessControlType.Deny)
            {
                if ((rights & required & ~shared) != 0) return CannotOpen;
                denied[who] = blocked | rights;
                continue;
            }
            // 只抵扣排在许可之前、明确覆盖同一主体或所有人的拒绝项，不猜测本机和域组成员关系。
            FileSystemRights blockedForAll;
            denied.TryGetValue(Everyone, out blockedForAll);
            rights &= ~(blocked | blockedForAll);
            untrusted |= rights;
            if (who == Users || who == Everyone || who == Authenticated) shared |= rights;
        }
        if ((shared & required) != required) return CannotOpen;
        if ((untrusted & replace) != 0) return application ? 1 : ReplaceableParent;
        if (!protectedOwner || (untrusted & (FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0)
            return application ? 1 : EditableParent;
        if (application && (untrusted & FileSystemRights.Write) != 0) return 1;
        return 0;
    }

    /// <summary>创建时一次性指定权限，不扩大父目录或用户文件夹的访问范围。</summary>
    internal static DirectorySecurity NewDirectory()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(new SecurityIdentifier(Admin));
        foreach (string sid in new[] { Admin, SystemSid, Users })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),
                sid == Users ? FileSystemRights.ReadAndExecute : FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // 安装器写出的子文件的所有者可能是具体账户。只限制新目录内的继承项，管理员仍通过管理员组管理文件。
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(OwnerRights), FileSystemRights.ReadPermissions,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
        return security;
    }
}
