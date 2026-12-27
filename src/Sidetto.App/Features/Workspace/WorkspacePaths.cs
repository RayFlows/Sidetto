// 文件职责：工作区路径的规范化、包含关系与保留名称规则，不访问真实文件系统。
using System.Security.Principal;

namespace Sidetto.App;

internal static class WorkspacePaths
{
    internal const string DefaultFolderName = "SidettoWorkspace";
    internal const string DefaultPublicFallback = @"C:\Users\Public";
    internal const string MetadataFolderName = ".sidetto";
    internal const string ConfigFileName = "workspace.json";
    internal const string TransactionFolderName = "transactions";
    internal const string TransactionPrefix = ".sidetto-txn-";
    internal const string UndoPrefix = ".sidetto-undo-";
    internal const int ConfigVersion = 1;
    internal const int MaxConfigBytes = 64 * 1024;

    internal static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path.Trim());
        string root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    internal static string DefaultRoot(string publicFolder) =>
        Normalize(Path.Combine(publicFolder, DefaultFolderName));

    internal static string MetadataDirectory(string publicRoot) =>
        Normalize(Path.Combine(publicRoot, MetadataFolderName));

    internal static string ConfigPath(string publicRoot) =>
        Normalize(Path.Combine(MetadataDirectory(publicRoot), ConfigFileName));

    internal static string TransactionsDirectory(string publicRoot) =>
        Normalize(Path.Combine(MetadataDirectory(publicRoot), TransactionFolderName));

    /// <summary>判断路径是否为本地卷上的绝对路径；本轮拒绝 UNC 与设备路径。</summary>
    internal static bool IsSupportedLocalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(trimmed)) return false;
        if (trimmed.Length >= 2 && trimmed[1] == ':' && !char.IsLetter(trimmed[0])) return false;
        return true;
    }

    internal static bool EqualsPath(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    internal static bool IsSameOrInside(string ancestor, string candidate)
    {
        string a = Normalize(ancestor), c = Normalize(candidate);
        if (string.Equals(a, c, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = a.EndsWith(Path.DirectorySeparatorChar) ? a : a + Path.DirectorySeparatorChar;
        return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSameOrContains(string candidate, string descendant) => IsSameOrInside(descendant, candidate);

    internal static bool IsReservedName(string name) =>
        string.Equals(name, MetadataFolderName, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(TransactionPrefix, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(UndoPrefix, StringComparison.OrdinalIgnoreCase);

    internal static bool IsWithinMetadata(string path, string publicRoot) =>
        IsSameOrInside(MetadataDirectory(publicRoot), path);

    /// <summary>判断路径是否为固定公共根目录的上级目录（或等于公共根目录）；迁移会因此可能移动配置。</summary>
    internal static bool ContainsFixedPublicRoot(string path, string publicRoot)
    {
        try
        {
            string candidate = Normalize(path);
            string root = Normalize(publicRoot);
            return IsSameOrInside(candidate, root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return false; }
    }

    /// <summary>目标与当前工作区不能相同或互相包含，避免递归迁移和自覆盖。</summary>
    internal static WorkspacePathValidation ValidateSwitchTarget(string current, string target)
    {
        string currentPath, targetPath;
        try
        {
            if (!IsSupportedLocalPath(current)) return WorkspacePathValidation.CurrentUnsupported;
            if (!IsSupportedLocalPath(target)) return WorkspacePathValidation.TargetUnsupported;
            currentPath = Normalize(current);
            targetPath = Normalize(target);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return WorkspacePathValidation.TargetUnsupported;
        }
        if (string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase))
            return WorkspacePathValidation.SameAsCurrent;
        if (IsSameOrInside(currentPath, targetPath))
            return WorkspacePathValidation.InsideCurrent;
        if (IsSameOrInside(targetPath, currentPath))
            return WorkspacePathValidation.ContainsCurrent;
        return WorkspacePathValidation.Valid;
    }

    internal static string LongPath(string path)
    {
        string full = Normalize(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    internal static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException();
    }
}

internal enum WorkspacePathValidation
{
    Valid,
    CurrentUnsupported,
    TargetUnsupported,
    SameAsCurrent,
    InsideCurrent,
    ContainsCurrent,
}
