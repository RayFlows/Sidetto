// 文件职责：共享工作区的 Windows 安全平台契约，供配置保护、权限检查与授权使用。
namespace Sidetto.Windows.Platform.Workspace;

internal sealed record WorkspaceSecurityCheck(bool Allowed, string? Reason);

internal interface IWorkspaceSecurityPlatform
{
    /// <summary>检查目录对当前桌面账户（sid 为 null）或指定 SID 的有效修改权限。</summary>
    WorkspaceSecurityCheck Check(string directory, string? sid, string? accountName);

    /// <summary>创建或补齐工作区目录对指定 SID 的 (OI)(CI)M 授权。</summary>
    void EnsureDirectoryAcl(string directory, IReadOnlyList<string> sids);

    /// <summary>为元数据目录和配置文件设置管理员/SYSTEM 可写、Users 只读的 ACL。</summary>
    void ProtectMetadata(string metadataDirectory, string? configFile);

    /// <summary>为即将替换的临时配置文件应用受限 ACL。</summary>
    void ApplyProtectedFileAcl(string filePath);

    /// <summary>幂等为目录添加指定 SID 的 (OI)(CI)M 允许 ACE。</summary>
    void GrantModify(string directory, IReadOnlyList<string> sids);

    /// <summary>移除指定 SID 的显式 ACE；继承 ACE 不受影响。</summary>
    void RemoveExplicitSid(string directory, string sid);
}

internal sealed record WorkspaceLockedFileInfo(string Path, IReadOnlyList<string> Processes);

internal interface IWorkspaceLockInspector
{
    Task<IReadOnlyList<WorkspaceLockedFileInfo>> FindLockedAsync(IReadOnlyList<string> files, CancellationToken cancellationToken = default);
}

internal interface IWorkspaceFolderOpener
{
    void Open(string directory);
}
