// 文件职责：拖入路径过滤、嵌套去重、工作区包含检查和基于迁移引擎的剪切导入。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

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
        if (_platform.IsReparsePoint(root)) return new([], false, UiText.WorkspaceReparsePoint);

        var selected = new List<string>();
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !WorkspacePaths.IsSupportedLocalPath(raw)) continue;
            string item;
            try { item = WorkspacePaths.Normalize(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { continue; }
            if (!File.Exists(item) && !Directory.Exists(item)) continue;
            if (WorkspacePaths.IsSameOrInside(root, item)) continue; // 已在工作区内：不做任何操作。
            if (WorkspacePaths.IsSameOrInside(item, root))
                return new([], false, string.Format(UiText.WorkspaceDropContainsWorkspace, item, root));
            if (!string.IsNullOrWhiteSpace(publicRoot) &&
                (WorkspacePaths.EqualsPath(item, publicRoot) || WorkspacePaths.IsSameOrInside(item, publicRoot)))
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

    internal WorkspaceDropPlan Plan(WorkspaceDropSelection selection, string workspaceRoot, bool targetIsPublicRoot,
        CancellationToken ct = default)
    {
        if (selection.Error != null || selection.Ignored)
            return new(selection, [], [], 0, 0, selection.Error);
        var conflicts = new List<WorkspaceConflict>();
        var locked = new List<WorkspaceLockedFile>();
        long totalBytes = 0;
        int fileCount = 0;
        foreach (string item in selection.Paths)
        {
            ct.ThrowIfCancellationRequested();
            var request = new WorkspaceTransferRequest(
                Path.GetDirectoryName(item) ?? item, workspaceRoot, WorkspaceTransferMode.Move,
                WorkspaceConflictChoice.Skip, TargetIsPublicRoot: targetIsPublicRoot, SourceItemPath: item);
            var plan = _engine.PlanCore(request, ct);
            if (plan.Error != null)
                return new(selection, conflicts, locked, totalBytes, fileCount, plan.Error);
            conflicts.AddRange(plan.Conflicts);
            locked.AddRange(plan.LockedFiles);
            totalBytes += plan.TotalBytes;
            fileCount += plan.FileCount;
        }
        return new(selection, conflicts, locked, totalBytes, fileCount, null);
    }

    internal async Task<WorkspaceTransferResult> ExecuteAsync(WorkspaceDropSelection selection, string workspaceRoot,
        bool targetIsPublicRoot, WorkspaceConflictChoice conflicts, IProgress<WorkspaceProgress>? progress,
        CancellationToken ct = default)
    {
        if (selection.Ignored) return new(WorkspaceTransferOutcome.Succeeded, 0, 0, [], [], null);
        if (selection.Error != null) return Failed(selection.Error);
        if (conflicts == WorkspaceConflictChoice.Cancel)
            return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceConflictCanceled);

        // 预检占用，避免任何修改后再报告失败。
        var preflight = Plan(selection, workspaceRoot, targetIsPublicRoot, ct);
        if (preflight.Error != null) return Failed(preflight.Error);
        if (preflight.LockedFiles.Count > 0)
            return new(WorkspaceTransferOutcome.Failed, 0, 0,
                preflight.LockedFiles.Select(item => item.Path).ToArray(), [],
                string.Format(UiText.WorkspaceLockedBody, string.Join("\n", preflight.LockedFiles.Select(item => item.Path))));

        int moved = 0, skipped = 0;
        foreach (string item in selection.Paths)
        {
            ct.ThrowIfCancellationRequested();
            var request = new WorkspaceTransferRequest(
                Path.GetDirectoryName(item) ?? item, workspaceRoot, WorkspaceTransferMode.Move, conflicts,
                TargetIsPublicRoot: targetIsPublicRoot, SourceItemPath: item);
            var result = await _engine.ExecuteAsync(request, progress, ct).ConfigureAwait(false);
            moved += result.MovedOrCopied;
            skipped += result.Skipped;
            if (result.Outcome != WorkspaceTransferOutcome.Succeeded)
                return result with { MovedOrCopied = moved, Skipped = skipped };
        }
        return new(WorkspaceTransferOutcome.Succeeded, moved, skipped, [], [], null);
    }

    private static WorkspaceTransferResult Failed(string error) =>
        new(WorkspaceTransferOutcome.Failed, 0, 0, [], [], error);
}
