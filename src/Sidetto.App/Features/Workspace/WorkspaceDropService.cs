// 文件职责：对拖入和选取的路径统一过滤、嵌套去重，检查工作区包含关系并复用迁移引擎复制或移动。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

/// <summary>从选择方式到真正写盘始终使用同一份来源、目标和操作，重试时不重读选项。</summary>
internal sealed record WorkspaceDropRequest(IReadOnlyList<string> Paths, string Target, WorkspaceTransferMode Mode,
    IReadOnlySet<WorkspaceConflict>? ApprovedOverwrites = null);

internal sealed record WorkspaceDropSelection(IReadOnlyList<string> Paths, bool Ignored, string? Error)
{
    internal static WorkspaceDropSelection Nothing => new([], true, null);
}

internal sealed record WorkspaceDropPlan(
    WorkspaceDropSelection Selection,
    IReadOnlyList<WorkspaceConflict> Conflicts,
    IReadOnlyList<WorkspaceLockedFile> LockedFiles,
    long TotalBytes,
    int FileCount,
    string? Error)
{
    internal bool HasConflicts => Conflicts.Count > 0;
    internal bool BlockedByLocks => LockedFiles.Count > 0;
}

internal sealed class WorkspaceDropService
{
    private readonly IWorkspacePlatform _platform;
    private readonly WorkspaceTransferEngine _engine;

    internal WorkspaceDropService(IWorkspacePlatform platform, WorkspaceTransferEngine engine)
    {
        _platform = platform;
        _engine = engine;
    }

    internal WorkspaceDropSelection Prepare(IReadOnlyList<string> paths, string workspaceRoot, string? publicRoot = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !WorkspacePaths.IsSupportedLocalPath(workspaceRoot))
            return new([], false, UiText.WorkspacePathUnsupported);
        string root;
        try { root = WorkspacePaths.Normalize(workspaceRoot); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return new([], false, UiText.WorkspacePathUnsupported); }
        if (!_platform.IsDriveReady(root)) return new([], false, UiText.WorkspaceDriveOffline);
        if (!_platform.DirectoryExists(root)) return new([], false, UiText.WorkspaceMissing);
        if (_platform.IsReparsePoint(root)) return new([], false, string.Format(UiText.WorkspaceReparsePoint, root));

        var selected = new List<string>();
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !WorkspacePaths.IsSupportedLocalPath(raw)) continue;
            string item;
            try { item = WorkspacePaths.Normalize(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { continue; }
            if (Path.GetDirectoryName(item) == null) return new([], false, UiText.WorkspaceImportDriveError);
            if (!File.Exists(item) && !Directory.Exists(item)) continue;
            if (WorkspacePaths.IsSameOrInside(root, item)) continue; // 已在工作区内：不做任何操作。
            if (WorkspacePaths.IsSameOrInside(item, root))
                return new([], false, string.Format(UiText.WorkspaceDropContainsWorkspace, item, root));
            if (!string.IsNullOrWhiteSpace(publicRoot) &&
                (WorkspacePaths.IsWithinMetadata(item, publicRoot) || WorkspacePaths.IsSameOrInside(item, publicRoot)))
                return new([], false, string.Format(UiText.WorkspaceDropContainsFixedRoot, item, publicRoot));
            selected.Add(item);
        }
        if (selected.Count == 0) return WorkspaceDropSelection.Nothing;

        var kept = new List<string>();
        foreach (string item in selected.OrderBy(path => path.Length))
        {
            if (kept.Any(parent => WorkspacePaths.IsSameOrInside(parent, item))) continue;
            kept.Add(item);
        }
        return new(kept, false, null);
    }

    /// <summary>预检整批操作，复制即使在同一个卷上也需要为全部副本预留空间。</summary>
    internal WorkspaceDropPlan Plan(WorkspaceDropSelection selection, string workspaceRoot, bool targetIsPublicRoot,
        WorkspaceTransferMode mode, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (selection.Error != null || selection.Ignored)
            return new(selection, [], [], 0, 0, selection.Error);
        var conflicts = new List<WorkspaceConflict>();
        var batch = new WorkspaceBatchTargets();
        var locked = new List<WorkspaceLockedFile>();
        long totalBytes = 0, copyBytes = 0;
        int fileCount = 0;
        foreach (string item in selection.Paths)
        {
            ct.ThrowIfCancellationRequested();
            var request = new WorkspaceTransferRequest(
                Path.GetDirectoryName(item) ?? item, workspaceRoot, mode,
                WorkspaceConflictChoice.Skip, TargetIsPublicRoot: targetIsPublicRoot, SourceItemPath: item);
            var plan = _engine.PlanCore(request, ct, batch);
            if (plan.Error != null)
                return new(selection, conflicts, locked, totalBytes, fileCount, plan.Error);
            conflicts.AddRange(plan.Conflicts);
            locked.AddRange(plan.LockedFiles);
            totalBytes += plan.TotalBytes;
            if (mode == WorkspaceTransferMode.Copy || !plan.IsSameVolume) copyBytes += plan.TotalBytes;
            fileCount += plan.FileCount;
        }
        // 每一项都能放得下，不代表整批可以。写入第一项之前先合计所需空间。
        return new(selection, conflicts, locked, totalBytes, fileCount, _engine.SpaceError(workspaceRoot, copyBytes));
    }

    /// <summary>未持有工作区互斥锁的调用方可在后台执行整批操作。</summary>
    internal Task<WorkspaceTransferResult> ExecuteAsync(WorkspaceDropSelection selection, string workspaceRoot,
        bool targetIsPublicRoot, WorkspaceTransferMode mode, WorkspaceConflictChoice conflicts, IProgress<WorkspaceProgress>? progress,
        CancellationToken ct = default, IReadOnlySet<WorkspaceConflict>? approvedOverwrites = null) =>
        Task.Run(() => ExecuteCore(selection, workspaceRoot, targetIsPublicRoot, mode, conflicts, progress, ct, approvedOverwrites));

    /// <summary>在持锁的同一个后台线程上完成复核和逐项事务。只有正在执行的那一项可以回滚。</summary>
    internal WorkspaceTransferResult ExecuteCore(WorkspaceDropSelection selection, string workspaceRoot,
        bool targetIsPublicRoot, WorkspaceTransferMode mode, WorkspaceConflictChoice conflicts, IProgress<WorkspaceProgress>? progress,
        CancellationToken ct, IReadOnlySet<WorkspaceConflict>? approvedOverwrites)
    {
        if (selection.Ignored) return new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null);
        if (selection.Error != null) return Failed(selection.Error);
        if (conflicts == WorkspaceConflictChoice.Cancel)
            return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceConflictCanceled);

        // 预检占用，避免任何修改后再报告失败。
        WorkspaceDropPlan preflight;
        try { preflight = Plan(selection, workspaceRoot, targetIsPublicRoot, mode, ct); }
        catch (OperationCanceledException) { return Canceled(); }
        if (preflight.Error != null) return Failed(preflight.Error);
        if (conflicts == WorkspaceConflictChoice.Overwrite &&
            !WorkspaceConflict.AllowsOverwrite(preflight.Conflicts, approvedOverwrites))
            return Failed(UiText.WorkspaceConflictChanged);
        if (preflight.LockedFiles.Count > 0)
            return new(WorkspaceTransferOutcome.Failed, 0, 0,
                preflight.LockedFiles.Select(item => item.Path).ToArray(), [],
                string.Format(UiText.WorkspaceLockedBody, string.Join("\n", preflight.LockedFiles.Select(item => item.Path))));

        int moved = 0, skipped = 0, directories = 0;
        List<string> warnings = [];
        foreach (string item in selection.Paths)
        {
            if (ct.IsCancellationRequested) return Finish(Canceled(), item);
            var request = new WorkspaceTransferRequest(
                Path.GetDirectoryName(item) ?? item, workspaceRoot, mode, conflicts,
                TargetIsPublicRoot: targetIsPublicRoot, SourceItemPath: item, ApprovedOverwrites: approvedOverwrites);
            var result = _engine.ExecuteCore(request, progress, ct);
            moved += result.MovedOrCopied;
            skipped += result.Skipped;
            directories += result.CreatedDirectories;
            if (result.CleanupWarning != null) warnings.Add(result.CleanupWarning);
            if (result.Outcome != WorkspaceTransferOutcome.Succeeded)
                return Finish(result, item);
        }
        return new(WorkspaceTransferOutcome.Succeeded, moved, skipped, [], [], null, Summary(), directories);

        WorkspaceTransferResult Finish(WorkspaceTransferResult result, string item)
        {
            bool partial = moved > 0 || directories > 0;
            return result with
            {
                Outcome = partial && result.Outcome == WorkspaceTransferOutcome.RolledBack ?
                    WorkspaceTransferOutcome.Failed : result.Outcome,
                MovedOrCopied = moved, Skipped = skipped, CreatedDirectories = directories, CleanupWarning = Summary(),
                Error = partial ? string.Format(UiText.WorkspaceDropPartial, moved, directories,
                    workspaceRoot, item, result.Error) : result.Error,
            };
        }

        string? Summary() => warnings.Count == 0 ? null : string.Join("\n\n", warnings);
    }

    /// <summary>在预检或两项事务之间取消时，没有正在执行的回滚。</summary>
    internal static WorkspaceTransferResult Canceled() =>
        new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceDropCanceled);

    private static WorkspaceTransferResult Failed(string error) =>
        new(WorkspaceTransferOutcome.Failed, 0, 0, [], [], error);
}
