// 文件职责：面向界面的共享工作区门面，串行化切换/导入，协调权限、配置与迁移引擎。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed record WorkspaceSwitchRequest(
    WorkspaceLocation Location,
    string Target,
    bool TransferFiles,
    bool KeepOriginal,
    WorkspaceConflictChoice Conflicts,
    IReadOnlySet<WorkspaceConflict>? ApprovedOverwrites = null);

internal sealed record WorkspaceSwitchResult(
    WorkspaceTransferOutcome Outcome,
    int MovedOrCopied,
    int Skipped,
    IReadOnlyList<string> LockedFiles,
    IReadOnlyList<string> RollbackResidue,
    string? Error,
    WorkspaceLocation? Location,
    string? CleanupWarning = null)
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
    bool Ignored,
    string? CleanupWarning = null,
    int CreatedDirectories = 0)
{
    internal bool Succeeded => Outcome == WorkspaceTransferOutcome.Succeeded;
    internal bool Imported => Succeeded && !Ignored && (MovedOrCopied > 0 || CreatedDirectories > 0);
}

internal interface ISharedWorkspaceService
{
    WorkspaceLocation? Current { get; }
    string PublicRoot { get; }
    string CurrentPath { get; }

    Task<WorkspaceLocation> LoadAsync(CancellationToken cancellationToken = default);
    Task<WorkspaceAccessReport> CheckAccessAsync(string? target = null, CancellationToken cancellationToken = default);
    Task<WorkspaceGrantResult> GrantAccessAsync(WorkspaceAccessReport consent, CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchPlan> PlanSwitchAsync(string target, bool transferFiles, bool keepOriginal,
        CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchResult> SwitchAsync(WorkspaceSwitchRequest request,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<WorkspaceSwitchResult> SwitchWithoutMigrationAsync(string target, CancellationToken cancellationToken = default);
    Task<WorkspaceDropPlan> PlanDropAsync(WorkspaceDropRequest request, CancellationToken cancellationToken = default);
    Task<WorkspaceDropResult> ImportDroppedAsync(WorkspaceDropRequest request, WorkspaceConflictChoice conflicts,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default);
    void OpenCurrentFolder();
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
            return location;
        }
        finally { _loadGate.Release(); }
    }

    public async Task<WorkspaceAccessReport> CheckAccessAsync(string? target = null, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return await _access.CheckAsync(target ?? location.CurrentPath, cancellationToken).ConfigureAwait(false);
    }

    public Task<WorkspaceGrantResult> GrantAccessAsync(WorkspaceAccessReport consent, CancellationToken cancellationToken = default) =>
        _access.GrantAsync(consent, cancellationToken);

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
            if (request.Conflicts == WorkspaceConflictChoice.Overwrite &&
                !WorkspaceConflict.AllowsOverwrite(preflight.Conflicts, request.ApprovedOverwrites))
                return SwitchFailed(location, UiText.WorkspaceConflictChanged);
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
                ConfigPath: latest.ConfigPath,
                ApprovedOverwrites: request.ApprovedOverwrites);
            var transferResult = _engine.ExecuteCore(transfer, progress, cancellationToken);
            if (transferResult.Outcome != WorkspaceTransferOutcome.Succeeded)
                return new WorkspaceSwitchResult(transferResult.Outcome, transferResult.MovedOrCopied, transferResult.Skipped,
                    transferResult.LockedFiles, transferResult.RollbackResidue, transferResult.Error, null);
            return new WorkspaceSwitchResult(WorkspaceTransferOutcome.Succeeded, transferResult.MovedOrCopied,
                transferResult.Skipped, [], [], null,
                latest with { CurrentPath = normalizedTarget, UsingFallback = false, LoadWarning = null },
                transferResult.CleanupWarning);
        }, cancellationToken).ConfigureAwait(false);

        // 另一个窗口抢先切换时，返回的是锁内读到的实际位置，下一次操作应基于它重新确认。
        if (result.Location != null) _current = result.Location;
        if (result.Succeeded) _log(string.Format(UiText.WorkspaceSwitchSuccess, target), LogLevel.Info);
        else if (result.Error != null) _log(string.Format(UiText.WorkspaceMoveFailedLog, target, result.Error), LogLevel.Warning);
        return result;
    }

    /// <summary>仅切换目录也要在写入锁内核对原位置，与迁移共用权限检查和配置提交。</summary>
    public async Task<WorkspaceSwitchResult> SwitchWithoutMigrationAsync(string target, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return await SwitchAsync(new(location, target, false, false, WorkspaceConflictChoice.Skip),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把路径探测与文件清点都放到后台；用户确认时看到的目录必须与正在使用的工作区一致。</summary>
    public async Task<WorkspaceDropPlan> PlanDropAsync(WorkspaceDropRequest request, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var selection = WorkspacePaths.EqualsPath(request.Target, location.CurrentPath)
                ? _drop.Prepare(request.Paths, location.CurrentPath, location.PublicRoot)
                : new WorkspaceDropSelection([], false, UiText.WorkspaceChangedConcurrently);
            return _drop.Plan(selection, location.CurrentPath,
                WorkspacePaths.EqualsPath(location.CurrentPath, location.PublicRoot), request.Mode, cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>取得工作区写入权后复核目录及来源，避免用户选择操作后导入到被其他窗口改过的目录。</summary>
    public async Task<WorkspaceDropResult> ImportDroppedAsync(WorkspaceDropRequest request, WorkspaceConflictChoice conflicts,
        IProgress<WorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var location = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (conflicts == WorkspaceConflictChoice.Cancel)
            return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceConflictCanceled, false);
        var result = await _configStore.Gate.RunAsync<WorkspaceDropResult>(() =>
        {
            var latest = _configStore.LoadCore();
            if (!WorkspacePaths.EqualsPath(latest.CurrentPath, location.CurrentPath) ||
                !WorkspacePaths.EqualsPath(latest.CurrentPath, request.Target))
                return DropFailed(UiText.WorkspaceChangedConcurrently);
            var selection = _drop.Prepare(request.Paths, latest.CurrentPath, latest.PublicRoot);
            if (selection.Ignored) return new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null, true);
            if (selection.Error != null) return DropFailed(selection.Error);
            bool targetIsPublic = WorkspacePaths.EqualsPath(latest.CurrentPath, latest.PublicRoot);
            var dropped = _drop.ExecuteCore(selection, latest.CurrentPath, targetIsPublic, request.Mode, conflicts,
                progress, cancellationToken, request.ApprovedOverwrites);
            return new WorkspaceDropResult(dropped.Outcome, dropped.MovedOrCopied, dropped.Skipped, dropped.LockedFiles,
                dropped.RollbackResidue, dropped.Error, false, dropped.CleanupWarning, dropped.CreatedDirectories);
        }, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            if (result.Ignored) _log(UiText.WorkspaceDropIgnored, LogLevel.Info);
            else if (!result.Imported) _log(UiText.WorkspaceDropUnchanged, LogLevel.Info);
            else if (result.CreatedDirectories > 0 || result.Skipped > 0)
                _log(string.Format(UiText.WorkspaceDropSummary, result.MovedOrCopied, result.CreatedDirectories, result.Skipped), LogLevel.Info);
            else _log(string.Format(request.Mode == WorkspaceTransferMode.Copy ? UiText.WorkspaceCopySuccess :
                UiText.WorkspaceMoveSuccess, result.MovedOrCopied), LogLevel.Info);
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

    public async Task<WorkspaceAccessReport> RefreshAfterAccountChangedAsync(CancellationToken cancellationToken = default)
    {
        if (_current == null) return new(PublicRoot, [], null);
        return await _access.CheckAsync(_current.CurrentPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAccountAsync(string sid, CancellationToken cancellationToken = default)
    {
        var folders = await _configStore.Gate.RunAsync(_configStore.CleanupPathsCore, cancellationToken).ConfigureAwait(false);
        if (folders.Length > 0)
            await _access.RemoveAccountAsync(folders.Last(), PublicRoot, sid, cancellationToken).ConfigureAwait(false);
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
