// 文件职责：面向界面的共享工作区门面，串行化切换/导入，协调权限、配置与迁移引擎。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed record WorkspaceSwitchRequest(
    WorkspaceLocation Location,
    string Target,
    bool TransferFiles,
    bool KeepOriginal,
    WorkspaceConflictChoice Conflicts);

internal sealed record WorkspaceSwitchResult(
    WorkspaceTransferOutcome Outcome,
    int MovedOrCopied,
    int Skipped,
    IReadOnlyList<string> LockedFiles,
    IReadOnlyList<string> RollbackResidue,
    string? Error,
    WorkspaceLocation? Location)
{
    internal bool Succeeded => Outcome == WorkspaceTransferOutcome.Succeeded;
}

internal sealed record WorkspaceSwitchPlan(
    WorkspaceLocation Location,
    string Target,
    bool TransferFiles,
    bool KeepOriginal,
    IReadOnlyList<WorkspaceConflict> Conflicts,
    IReadOnlyList<WorkspaceLockedFile> LockedFiles,
    long TotalBytes,
    int FileCount,
    bool IsSameVolume,
    string? Error)
{
    internal bool HasConflicts => Conflicts.Count > 0;
    internal bool BlockedByLocks => LockedFiles.Count > 0;
}

internal sealed record WorkspaceDropResult(
    WorkspaceTransferOutcome Outcome,
    int MovedOrCopied,
    int Skipped,
    IReadOnlyList<string> LockedFiles,
    IReadOnlyList<string> RollbackResidue,
    string? Error,
    bool Ignored)
{
    internal bool Succeeded => Outcome == WorkspaceTransferOutcome.Succeeded;
}

internal interface ISharedWorkspaceService
{
    WorkspaceLocation? Current { get; }
    string PublicRoot { get; }
    string CurrentPath { get; }

    Task<WorkspaceLocation> LoadAsync(CancellationToken cancellationToken = default);
    Task<WorkspaceAccessReport> CheckAccessAsync(string? target = null, CancellationToken cancellationToken = default);
    Task<WorkspaceGrantResult> GrantAccessAsync(string target, CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchPlan> PlanSwitchAsync(string target, bool transferFiles, bool keepOriginal,
        CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchResult> SwitchAsync(WorkspaceSwitchRequest request,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchResult> SwitchWithoutMigrationAsync(string target, CancellationToken cancellationToken = default);
    Task<WorkspaceDropPlan> PlanDropAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
    Task<WorkspaceDropResult> ImportDroppedAsync(IReadOnlyList<string> paths, WorkspaceConflictChoice conflicts,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default);
    void OpenCurrentFolder();
    Task<WorkspaceGrantResult> SyncAfterAccountCreatedAsync(LoginAccount account, CancellationToken cancellationToken = default);
    Task<WorkspaceAccessReport> RefreshAfterAccountChangedAsync(CancellationToken cancellationToken = default);
    Task RemoveAccountAsync(string sid, CancellationToken cancellationToken = default);
}

internal sealed class SharedWorkspaceService : ISharedWorkspaceService
{
    private readonly IWorkspacePlatform _platform;
    private readonly WorkspaceConfigStore _configStore;
    private readonly WorkspaceAccessService _access;
    private readonly WorkspaceTransferEngine _engine;
    private readonly WorkspaceDropService _drop;
    private readonly IWorkspaceFolderOpener _opener;
    private readonly Action<string, LogLevel> _log;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private WorkspaceLocation? _current;

    internal SharedWorkspaceService(IWorkspacePlatform platform, WorkspaceConfigStore configStore,
        WorkspaceAccessService access, WorkspaceTransferEngine engine, IWorkspaceFolderOpener opener,
        Action<string, LogLevel> log)
    {
        _platform = platform;
        _configStore = configStore;
        _access = access;
        _engine = engine;
        _opener = opener;
        _log = log;
        _drop = new(platform, engine);
    }

    public WorkspaceLocation? Current => _current;
    public string PublicRoot => _configStore.PublicRoot;
    public string CurrentPath => (_current ?? throw new InvalidOperationException(UiText.WorkspaceMissing)).CurrentPath;

    public async Task<WorkspaceLocation> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_current != null) return _current;
        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_current != null) return _current;
            var location = await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _configStore.Gate.RunAsync(() => _engine.RecoverPending(message => _log(message, LogLevel.Warning)),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            {
                _log(string.Format(UiText.WorkspaceRecoveryFailed, "", ex.Message), LogLevel.Warning);
            }
            _current = location;
            if (_platform.IsAdministrator)
            {
                try
                {
                    var sync = await _access.SyncAllAsync(location.CurrentPath, location.PublicRoot, cancellationToken)
                        .ConfigureAwait(false);
                    if (!sync.Succeeded && sync.Error != null)
                        _log(string.Format(UiText.WorkspaceAccessSyncWarning, sync.Error), LogLevel.Warning);
                }
                catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
                {
                    _log(string.Format(UiText.WorkspaceAccessSyncWarning, ex.Message), LogLevel.Warning);
                }
            }
            return location;
        }
        finally { _loadGate.Release(); }
    }

    public async Task<WorkspaceAccessReport> CheckAccessAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return await _access.CheckAsync(target ?? location.CurrentPath, cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkspaceGrantResult> GrantAccessAsync(string target, CancellationToken cancellationToken = default) =>
        _access.GrantAsync(target, cancellationToken);

    public async Task<WorkspaceSwitchPlan> PlanSwitchAsync(string target, bool transferFiles, bool keepOriginal,
        CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        string? pathError = CheckSwitchPath(location.CurrentPath, target, location.PublicRoot, out string normalized);
        if (pathError != null) return EmptySwitchPlan(location, target, transferFiles, keepOriginal, pathError);
        if (!transferFiles)
            return new(location, normalized, false, keepOriginal, [], [], 0, 0, true, null);
        var mode = keepOriginal ? WorkspaceTransferMode.Copy : WorkspaceTransferMode.Move;
        var request = new WorkspaceTransferRequest(location.CurrentPath, normalized, mode, WorkspaceConflictChoice.Skip,
            SourceContainsMetadata: WorkspacePaths.EqualsPath(location.CurrentPath, location.PublicRoot),
            TargetIsPublicRoot: WorkspacePaths.EqualsPath(normalized, location.PublicRoot));
        var plan = await _engine.PlanAsync(request, cancellationToken).ConfigureAwait(false);
        return new(location, normalized, true, keepOriginal, plan.Conflicts, plan.LockedFiles, plan.TotalBytes,
            plan.FileCount, plan.IsSameVolume, plan.Error);
    }

    public async Task<WorkspaceSwitchResult> SwitchAsync(WorkspaceSwitchRequest request,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!_platform.IsAdministrator) return SwitchFailed(request.Location, UiText.LocalAdminRequired);
        string? pathError = CheckSwitchPath(location.CurrentPath, request.Target, location.PublicRoot, out string target);
        if (pathError != null) return SwitchFailed(location, pathError);
        var access = await _access.CheckAsync(target, cancellationToken).ConfigureAwait(false);
        if (!access.AllAllowed)
            return SwitchFailed(location, WorkspaceAccessService.ReportMissing(access));
        if (request.TransferFiles)
        {
            var preflight = await _engine.PlanAsync(new WorkspaceTransferRequest(
                location.CurrentPath, target,
                request.KeepOriginal ? WorkspaceTransferMode.Copy : WorkspaceTransferMode.Move,
                WorkspaceConflictChoice.Skip,
                SourceContainsMetadata: WorkspacePaths.EqualsPath(location.CurrentPath, location.PublicRoot),
                TargetIsPublicRoot: WorkspacePaths.EqualsPath(target, location.PublicRoot)), cancellationToken).ConfigureAwait(false);
            if (preflight.Error != null) return SwitchFailed(location, preflight.Error);
            if (preflight.LockedFiles.Count > 0)
                return new(WorkspaceTransferOutcome.Failed, 0, 0,
                    preflight.LockedFiles.Select(item => item.Path).ToArray(), [],
                    string.Format(UiText.WorkspaceLockedBody, string.Join("\n", preflight.LockedFiles.Select(item => item.Path))),
                    location);
        }
        var result = await _configStore.Gate.RunAsync<WorkspaceSwitchResult>(() =>
        {
            var latest = _configStore.LoadCore();
            if (!WorkspacePaths.EqualsPath(latest.CurrentPath, request.Location.CurrentPath))
                return SwitchFailed(latest, UiText.WorkspaceChangedConcurrently);
            string? latestError = CheckSwitchPath(latest.CurrentPath, target, latest.PublicRoot, out string normalizedTarget);
            if (latestError != null) return SwitchFailed(latest, latestError);
            if (!request.TransferFiles)
            {
                _configStore.SaveCore(normalizedTarget, _platform.GetCurrentUserSid());
                return new WorkspaceSwitchResult(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null,
                    latest with { CurrentPath = normalizedTarget, UsingFallback = false, LoadWarning = null });
            }
            string sid = _platform.GetCurrentUserSid();
            var transfer = new WorkspaceTransferRequest(
                latest.CurrentPath, normalizedTarget,
                request.KeepOriginal ? WorkspaceTransferMode.Copy : WorkspaceTransferMode.Move,
                request.Conflicts,
                SourceContainsMetadata: WorkspacePaths.EqualsPath(latest.CurrentPath, latest.PublicRoot),
                TargetIsPublicRoot: WorkspacePaths.EqualsPath(normalizedTarget, latest.PublicRoot),
                CommitConfig: () => _configStore.SaveCore(normalizedTarget, sid),
                ConfigPath: latest.ConfigPath);
            var transferResult = _engine.ExecuteCore(transfer, progress, cancellationToken);
            if (transferResult.Outcome != WorkspaceTransferOutcome.Succeeded)
                return new WorkspaceSwitchResult(transferResult.Outcome, transferResult.MovedOrCopied, transferResult.Skipped,
                    transferResult.LockedFiles, transferResult.RollbackResidue, transferResult.Error, null);
            return new WorkspaceSwitchResult(WorkspaceTransferOutcome.Succeeded, transferResult.MovedOrCopied,
                transferResult.Skipped, [], [], null,
                latest with { CurrentPath = normalizedTarget, UsingFallback = false, LoadWarning = null });
        }, cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            _current = result.Location;
            _log(string.Format(UiText.WorkspaceSwitchSuccess, target), LogLevel.Info);
        }
        else if (result.Error != null) _log(string.Format(UiText.WorkspaceMoveFailedLog, target, result.Error), LogLevel.Warning);
        return result;
    }

    public async Task<WorkspaceSwitchResult> SwitchWithoutMigrationAsync(string target, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!_platform.IsAdministrator) return SwitchFailed(location, UiText.LocalAdminRequired);
        string? pathError = CheckSwitchPath(location.CurrentPath, target, location.PublicRoot, out string normalized);
        if (pathError != null) return SwitchFailed(location, pathError);
        var access = await _access.CheckAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (!access.AllAllowed) return SwitchFailed(location, WorkspaceAccessService.ReportMissing(access));
        var result = await _configStore.Gate.RunAsync<WorkspaceSwitchResult>(() =>
        {
            var latest = _configStore.LoadCore();
            string? latestError = CheckSwitchPath(latest.CurrentPath, normalized, latest.PublicRoot, out string checkedTarget);
            if (latestError != null) return SwitchFailed(latest, latestError);
            _configStore.SaveCore(checkedTarget, _platform.GetCurrentUserSid());
            return new WorkspaceSwitchResult(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null,
                latest with { CurrentPath = checkedTarget, UsingFallback = false, LoadWarning = null });
        }, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            _current = result.Location;
            _log(string.Format(UiText.WorkspaceSwitchSuccess, normalized), LogLevel.Info);
        }
        return result;
    }

    public async Task<WorkspaceDropPlan> PlanDropAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var selection = _drop.Prepare(paths, location.CurrentPath, location.PublicRoot);
        if (selection.Ignored || selection.Error != null)
            return new(selection, [], [], 0, 0, selection.Error);
        return await Task.Run(() => _drop.Plan(selection, location.CurrentPath,
            WorkspacePaths.EqualsPath(location.CurrentPath, location.PublicRoot), cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkspaceDropResult> ImportDroppedAsync(IReadOnlyList<string> paths, WorkspaceConflictChoice conflicts,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var selection = _drop.Prepare(paths, location.CurrentPath, location.PublicRoot);
        if (selection.Ignored) return new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null, true);
        if (selection.Error != null) return DropFailed(selection.Error);
        if (conflicts == WorkspaceConflictChoice.Cancel)
            return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceConflictCanceled, false);
        var result = await _configStore.Gate.RunAsync<WorkspaceDropResult>(() =>
        {
            var latest = _configStore.LoadCore();
            if (!WorkspacePaths.EqualsPath(latest.CurrentPath, location.CurrentPath))
                return DropFailed(UiText.WorkspaceChangedConcurrently);
            bool targetIsPublic = WorkspacePaths.EqualsPath(latest.CurrentPath, latest.PublicRoot);
            var dropped = _drop.ExecuteAsync(selection, latest.CurrentPath, targetIsPublic, conflicts, progress, cancellationToken)
                .GetAwaiter().GetResult();
            return new WorkspaceDropResult(dropped.Outcome, dropped.MovedOrCopied, dropped.Skipped, dropped.LockedFiles,
                dropped.RollbackResidue, dropped.Error, false);
        }, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            if (result.Ignored) _log(UiText.WorkspaceDropIgnored, LogLevel.Info);
            else _log(string.Format(UiText.WorkspaceMoveSuccess, result.MovedOrCopied, location.CurrentPath), LogLevel.Info);
        }
        else if (result.Error != null) _log(string.Format(UiText.WorkspaceMoveFailedLog, location.CurrentPath, result.Error), LogLevel.Warning);
        return result;
    }

    public void OpenCurrentFolder()
    {
        if (_current == null) throw new InvalidOperationException(UiText.WorkspaceMissing);
        string path = _current.CurrentPath;
        if (!WorkspacePaths.IsSupportedLocalPath(path) || !_platform.IsDriveReady(path) || !_platform.DirectoryExists(path) ||
            _platform.IsReparsePoint(path))
            throw new InvalidOperationException(string.Format(UiText.WorkspaceOpenFailed, path));
        try { _opener.Open(path); }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
        { throw new InvalidOperationException(string.Format(UiText.WorkspaceOpenFailed, path), ex); }
    }

    public async Task<WorkspaceGrantResult> SyncAfterAccountCreatedAsync(LoginAccount account,
        CancellationToken cancellationToken = default)
    {
        string? current = _current?.CurrentPath;
        if (_current == null && !_platform.DirectoryExists(PublicRoot))
            return new WorkspaceGrantResult(true, null);
        var result = await _access.SyncAfterAccountCreatedAsync(current, PublicRoot, account, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && result.Error != null)
            _log(string.Format(UiText.WorkspaceAccessSyncWarning, result.Error), LogLevel.Warning);
        return result;
    }

    public async Task<WorkspaceAccessReport> RefreshAfterAccountChangedAsync(CancellationToken cancellationToken = default)
    {
        if (_current == null) return new(PublicRoot, [], null);
        return await _access.CheckAsync(_current.CurrentPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAccountAsync(string sid, CancellationToken cancellationToken = default)
    {
        await _access.RemoveAccountAsync(_current?.CurrentPath, PublicRoot, sid, cancellationToken).ConfigureAwait(false);
    }

    private string? CheckSwitchPath(string current, string target, string publicRoot, out string normalized)
    {
        normalized = target;
        var validation = WorkspacePaths.ValidateSwitchTarget(current, target);
        string? message = validation switch
        {
            WorkspacePathValidation.Valid => null,
            WorkspacePathValidation.CurrentUnsupported => UiText.WorkspacePathUnsupported,
            WorkspacePathValidation.TargetUnsupported => UiText.WorkspacePathUnsupported,
            WorkspacePathValidation.SameAsCurrent => UiText.WorkspaceTargetSame,
            WorkspacePathValidation.InsideCurrent => UiText.WorkspaceTargetInside,
            WorkspacePathValidation.ContainsCurrent => UiText.WorkspaceTargetContains,
            _ => UiText.WorkspacePathUnsupported,
        };
        if (message != null) return message;
        try { normalized = WorkspacePaths.Normalize(target); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return UiText.WorkspacePathUnsupported; }
        if (WorkspacePaths.ContainsFixedPublicRoot(normalized, publicRoot) &&
            !WorkspacePaths.EqualsPath(normalized, publicRoot))
            return UiText.WorkspaceTargetContainsFixedRoot;
        if (!_platform.IsDriveReady(normalized)) return UiText.WorkspaceDriveOffline;
        if (!_platform.DirectoryExists(normalized)) return UiText.WorkspaceMissing;
        if (_platform.IsReparsePoint(normalized)) return UiText.WorkspaceReparsePoint;
        return null;
    }

    private static WorkspaceSwitchPlan EmptySwitchPlan(WorkspaceLocation location, string target, bool transfer, bool keep, string error) =>
        new(location, target, transfer, keep, [], [], 0, 0, false, error);

    private static WorkspaceSwitchResult SwitchFailed(WorkspaceLocation? location, string error) =>
        new(WorkspaceTransferOutcome.Failed, 0, 0, [], [], error, location);

    private static WorkspaceDropResult DropFailed(string error) =>
        new(WorkspaceTransferOutcome.Failed, 0, 0, [], [], error, false);
}
