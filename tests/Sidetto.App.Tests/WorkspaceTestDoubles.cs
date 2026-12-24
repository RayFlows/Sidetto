// 文件职责：共享工作区测试替身，全部使用临时目录和内存状态，不访问真实 Public 或本机账户。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App.Tests;

internal sealed class FakeWorkspacePlatform : IWorkspacePlatform
{
    internal string PublicFolder { get; set; } = "";
    internal bool Administrator { get; set; } = true;
    internal string Sid { get; set; } = "S-1-5-21-test-desktop";
    internal bool DriveAvailable { get; set; } = true;
    internal long FreeSpace { get; set; } = long.MaxValue / 2;
    internal Func<string, string>? VolumeResolver { get; set; }
    internal HashSet<string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string GetPublicFolder() => PublicFolder;
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool IsReparsePoint(string path) => Links.Contains(WorkspacePaths.Normalize(path)) ||
        (File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    public bool IsAdministrator => Administrator;
    public string GetCurrentUserSid() => Sid;
    public string GetVolumeIdentity(string path) => VolumeResolver?.Invoke(path) ?? "V:" + (Path.GetPathRoot(Path.GetFullPath(path)) ?? "");
    public long GetAvailableFreeSpace(string path) => FreeSpace;
    public bool IsDriveReady(string path) => DriveAvailable;
}

internal sealed class FakeWorkspaceSecurity : IWorkspaceSecurityPlatform
{
    internal bool DefaultAllowed { get; set; } = true;
    internal bool AdministratorsAllowed { get; set; } = true;
    internal HashSet<string> DeniedSids { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> DeniedCurrent { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, HashSet<string>> Access { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal List<(string Directory, string[] Sids)> Grants { get; } = [];
    internal List<(string Directory, string Sid)> Removals { get; } = [];
    internal int ProtectCalls { get; private set; }
    internal int EnsureCalls { get; private set; }
    internal Exception? GrantError { get; set; }
    internal Exception? CheckError { get; set; }

    public WorkspaceSecurityCheck Check(string directory, string? sid, string? accountName)
    {
        if (CheckError != null) throw CheckError;
        string key = sid ?? "current";
        if ((sid == null ? DeniedCurrent : DeniedSids).Contains(key)) return new(false, UiText.WorkspaceAccessDenied);
        if (!DefaultAllowed)
        {
            bool granted = Access.TryGetValue(WorkspacePaths.Normalize(directory), out var set) && set.Contains(key);
            if (!granted) return new(false, UiText.WorkspaceAccessDenied);
        }
        return new(true, null);
    }

    public void EnsureDirectoryAcl(string directory, IReadOnlyList<string> sids)
    {
        EnsureCalls++;
        GrantModify(directory, sids);
    }

    public void ProtectMetadata(string metadataDirectory, string? configFile) => ProtectCalls++;

    public void ApplyProtectedFileAcl(string filePath) { }

    public void GrantModify(string directory, IReadOnlyList<string> sids)
    {
        if (GrantError != null) throw GrantError;
        string normalized = WorkspacePaths.Normalize(directory);
        Grants.Add((normalized, sids.ToArray()));
        if (!Access.TryGetValue(normalized, out var set)) Access[normalized] = set = new(StringComparer.OrdinalIgnoreCase);
        foreach (string sid in sids) set.Add(sid);
    }

    public void RemoveExplicitSid(string directory, string sid)
    {
        Removals.Add((WorkspacePaths.Normalize(directory), sid));
        if (Access.TryGetValue(WorkspacePaths.Normalize(directory), out var set)) set.Remove(sid);
    }
}

internal sealed class FakeWorkspaceLockInspector : IWorkspaceLockInspector
{
    internal Func<IReadOnlyList<string>, IReadOnlyList<WorkspaceLockedFileInfo>>? Handler { get; set; }

    public Task<IReadOnlyList<WorkspaceLockedFileInfo>> FindLockedAsync(IReadOnlyList<string> files,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Handler?.Invoke(files) ?? (IReadOnlyList<WorkspaceLockedFileInfo>)[]);
}

internal sealed class FakeWorkspaceFolderOpener : IWorkspaceFolderOpener
{
    internal string? LastOpened { get; private set; }
    internal Exception? Error { get; set; }
    public void Open(string directory)
    {
        if (Error != null) throw Error;
        LastOpened = directory;
    }
}

internal sealed class FakeSharedWorkspaceService : ISharedWorkspaceService
{
    internal WorkspaceLocation? Location { get; set; }
    internal WorkspaceAccessReport AccessReport { get; set; } = new("", [], null);
    internal WorkspaceGrantResult GrantResult { get; set; } = new(true, null);
    internal WorkspaceSwitchPlan? SwitchPlan { get; set; }
    internal Queue<WorkspaceSwitchResult> SwitchResults { get; } = new();
    internal Queue<WorkspaceDropPlan> DropPlans { get; } = new();
    internal Queue<WorkspaceDropResult> DropResults { get; } = new();
    internal WorkspaceSwitchResult SwitchWithoutMigrationResult { get; set; } =
        new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null, null);
    internal List<string> Calls { get; } = [];
    internal List<string> CheckedTargets { get; } = [];
    internal List<string> GrantedTargets { get; } = [];
    internal List<string> RemovedSids { get; } = [];
    internal string? OpenedFolder { get; private set; }
    internal bool IgnoreResult { get; set; } = true;

    internal void SetLocation(string path, string publicRoot = "")
    {
        if (publicRoot.Length == 0) publicRoot = Path.Combine(Path.GetTempPath(), "SidettoFakePublic");
        string defaultPath = WorkspacePaths.DefaultRoot(publicRoot);
        Location = new(publicRoot, WorkspacePaths.MetadataDirectory(publicRoot), WorkspacePaths.ConfigPath(publicRoot),
            defaultPath, path, false, null);
        AccessReport = new(path, [], null);
        SwitchWithoutMigrationResult = new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null, Location);
        SwitchPlan ??= new(Location, path, true, false, [], [], 0, 0, true, null);
    }

    public WorkspaceLocation? Current => Location;
    public string PublicRoot => Location?.PublicRoot ?? Path.Combine(Path.GetTempPath(), "SidettoFakePublic");
    public string CurrentPath => Location?.CurrentPath ?? PublicRoot;

    public Task<WorkspaceLocation> LoadAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Load");
        return Task.FromResult(Location ??= new(PublicRoot, WorkspacePaths.MetadataDirectory(PublicRoot),
            WorkspacePaths.ConfigPath(PublicRoot), WorkspacePaths.DefaultRoot(PublicRoot), WorkspacePaths.DefaultRoot(PublicRoot),
            false, null));
    }

    public Task<WorkspaceAccessReport> CheckAccessAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("Check:" + (target ?? ""));
        CheckedTargets.Add(target ?? CurrentPath);
        return Task.FromResult(AccessReport with { TargetPath = target ?? AccessReport.TargetPath });
    }

    public Task<WorkspaceGrantResult> GrantAccessAsync(string target, CancellationToken cancellationToken = default)
    {
        Calls.Add("Grant:" + target);
        GrantedTargets.Add(target);
        return Task.FromResult(GrantResult);
    }

    public Task<WorkspaceSwitchPlan> PlanSwitchAsync(string target, bool transferFiles, bool keepOriginal,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"Plan:{target}:{transferFiles}:{keepOriginal}");
        var location = Location ?? Location!;
        return Task.FromResult(SwitchPlan ?? new WorkspaceSwitchPlan(location, target, transferFiles, keepOriginal, [], [], 0, 0, true, null));
    }

    public Task<WorkspaceSwitchResult> SwitchAsync(WorkspaceSwitchRequest request,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Switch:{request.Target}:{request.Conflicts}");
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new WorkspaceProgress(UiText.WorkspacePhaseMoving, 1, 2, 0, 0, "file"));
        var result = SwitchResults.Count > 0 ? SwitchResults.Dequeue() : new WorkspaceSwitchResult(
            WorkspaceTransferOutcome.Succeeded, 1, 0, [], [], null,
            Location is { } loc ? loc with { CurrentPath = request.Target } : null);
        if (result.Succeeded && result.Location != null) Location = result.Location;
        else if (result.Succeeded) SetLocation(request.Target);
        return Task.FromResult(result);
    }

    public Task<WorkspaceSwitchResult> SwitchWithoutMigrationAsync(string target, CancellationToken cancellationToken = default)
    {
        Calls.Add("SwitchOnly:" + target);
        if (SwitchWithoutMigrationResult.Succeeded)
        {
            SetLocation(target, PublicRoot);
            SwitchWithoutMigrationResult = SwitchWithoutMigrationResult with { Location = Location };
        }
        return Task.FromResult(SwitchWithoutMigrationResult);
    }

    public Task<WorkspaceDropPlan> PlanDropAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        Calls.Add("PlanDrop:" + string.Join("|", paths));
        if (DropPlans.Count > 0)
        {
            var plan = DropPlans.Dequeue();
            IgnoreResult = plan.Selection.Ignored;
            return Task.FromResult(plan);
        }
        return Task.FromResult(new WorkspaceDropPlan(new WorkspaceDropSelection(paths, false, null), [], [], 0, 0, null));
    }

    public Task<WorkspaceDropResult> ImportDroppedAsync(IReadOnlyList<string> paths, WorkspaceConflictChoice conflicts,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Drop:{conflicts}:{string.Join("|", paths)}");
        progress?.Report(new WorkspaceProgress(UiText.WorkspacePhaseMoving, 1, 1, 0, 0, paths.FirstOrDefault() ?? ""));
        var result = DropResults.Count > 0 ? DropResults.Dequeue()
            : new WorkspaceDropResult(WorkspaceTransferOutcome.Succeeded, paths.Count, 0, [], [], null, false);
        return Task.FromResult(result);
    }

    public void OpenCurrentFolder()
    {
        Calls.Add("Open");
        OpenedFolder = CurrentPath;
    }

    public Task<WorkspaceGrantResult> SyncAfterAccountCreatedAsync(LoginAccount account, CancellationToken cancellationToken = default)
    {
        Calls.Add("Sync:" + account.Sid);
        return Task.FromResult(GrantResult);
    }

    public Task<WorkspaceAccessReport> RefreshAfterAccountChangedAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("Refresh");
        return Task.FromResult(AccessReport);
    }

    public Task RemoveAccountAsync(string sid, CancellationToken cancellationToken = default)
    {
        Calls.Add("Remove:" + sid);
        RemovedSids.Add(sid);
        return Task.CompletedTask;
    }
}
