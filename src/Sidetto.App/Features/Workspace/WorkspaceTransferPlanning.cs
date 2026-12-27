// 文件职责：统一规划迁移和拖入操作，核验根目录、来源、可用空间、批内重名与确认过的目标。
namespace Sidetto.App;

internal sealed partial class WorkspaceTransferEngine
{
    /// <summary>将目录清点和占用检查放在后台线程。</summary>
    internal async Task<WorkspaceTransferPlan> PlanAsync(WorkspaceTransferRequest request, CancellationToken cancellationToken = default) =>
        await Task.Run(() => PlanCore(request, cancellationToken), cancellationToken).ConfigureAwait(false);

    /// <summary>每个来源只遍历一次，批内目标索引跨来源共享，不需要预先写入占位文件。</summary>
    internal WorkspaceTransferPlan PlanCore(WorkspaceTransferRequest request, CancellationToken cancellationToken = default,
        WorkspaceBatchTargets? batch = null)
    {
        try
        {
            var (source, target, error) = ValidateRoots(request);
            if (error != null) return EmptyPlan(request, error);
            if (request.Conflicts == WorkspaceConflictChoice.Cancel)
                return EmptyPlan(request, UiText.WorkspaceConflictCanceled);
            var walk = WalkSource(source, request, cancellationToken);
            if (walk.Error != null) return EmptyPlan(request, walk.Error);
            var conflicts = CollectConflicts(walk.All, target, request, batch, cancellationToken);
            var lockedFiles = Array.Empty<WorkspaceLockedFile>();
            if (walk.Files.Count > 0)
            {
                var found = _locks.FindLockedAsync(walk.Files.Select(item => item.FullPath).ToArray(), cancellationToken)
                    .GetAwaiter().GetResult();
                lockedFiles = found.Select(item => new WorkspaceLockedFile(item.Path, item.Processes)).ToArray();
            }
            bool sameVolume = IsSameVolume(source, target);
            bool needsCopy = request.Mode == WorkspaceTransferMode.Copy || !sameVolume;
            return new(source, target, request.Mode, conflicts, walk.TotalBytes, walk.Files.Count, sameVolume,
                lockedFiles, needsCopy ? SpaceError(target, walk.TotalBytes) : null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
        {
            return EmptyPlan(request, ex.Message);
        }
    }

    /// <summary>复制和跨卷移动都要预留数据空间。可用空间为零时也要在移动原件之前给出提示。</summary>
    internal string? SpaceError(string target, long required)
    {
        if (required == 0) return null;
        if (!_platform.IsDriveReady(target)) return UiText.WorkspaceDriveOffline;
        long available = _platform.GetAvailableFreeSpace(target);
        return required > available ? string.Format(UiText.WorkspaceDiskSpace, target, required, available) : null;
    }

    /// <summary>拒绝互相包含的项目、元数据目录及经过重解析点的根路径。</summary>
    private (string Source, string Target, string? Error) ValidateRoots(WorkspaceTransferRequest request)
    {
        if (!WorkspacePaths.IsSupportedLocalPath(request.SourceRoot) || !WorkspacePaths.IsSupportedLocalPath(request.TargetRoot))
            return ("", "", UiText.WorkspacePathUnsupported);
        string target = WorkspacePaths.Normalize(request.TargetRoot);
        if (!SafeLocalPath(target) || !SafeLocalPath(WorkspacePaths.Normalize(request.SourceItemPath ?? request.SourceRoot)))
            return ("", target, UiText.WorkspaceReparsePoint);
        if (JournalRoot is { } records && !SafeLocalPath(records)) return ("", target, UiText.WorkspaceMetadataLink);
        if (OverlapsPersonalJournal(target) || OverlapsPersonalJournal(request.SourceItemPath ?? request.SourceRoot))
            return ("", target, UiText.WorkspaceConfigLocation);
        if (PublicRoot is { } fixedRoot && (WorkspacePaths.IsWithinMetadata(target, fixedRoot) ||
            WorkspacePaths.IsWithinMetadata(request.SourceItemPath ?? request.SourceRoot, fixedRoot) ||
            request.SourceItemPath != null && WorkspacePaths.ContainsFixedPublicRoot(request.SourceItemPath, fixedRoot)))
            return ("", target, string.Format(UiText.WorkspaceDropContainsFixedRoot, request.SourceItemPath ?? request.SourceRoot, fixedRoot));
        string source;
        if (request.SourceItemPath != null)
        {
            if (!WorkspacePaths.IsSupportedLocalPath(request.SourceItemPath)) return ("", target, UiText.WorkspacePathUnsupported);
            string item = WorkspacePaths.Normalize(request.SourceItemPath);
            if (!File.Exists(item) && !Directory.Exists(item)) return (Path.GetDirectoryName(item) ?? item, target, UiText.WorkspaceMissing);
            source = Path.GetDirectoryName(item) ?? Path.GetPathRoot(item) ?? item;
            if (File.Exists(target)) return (source, target, UiText.WorkspaceTargetIsFile);
            if (WorkspacePaths.EqualsPath(item, target)) return (source, target, UiText.WorkspaceTargetSame);
            if (WorkspacePaths.IsSameOrInside(item, target)) return (source, target, UiText.WorkspaceTargetInside);
            if (WorkspacePaths.IsSameOrInside(target, item)) return (source, target, UiText.WorkspaceTargetContains);
            return (source, target, null);
        }
        source = WorkspacePaths.Normalize(request.SourceRoot);
        if (!Directory.Exists(source)) return (source, target, UiText.WorkspaceMissing);
        if (File.Exists(target)) return (source, target, UiText.WorkspaceTargetIsFile);
        if (WorkspacePaths.EqualsPath(source, target)) return (source, target, UiText.WorkspaceTargetSame);
        if (WorkspacePaths.IsSameOrInside(source, target)) return (source, target, UiText.WorkspaceTargetInside);
        if (WorkspacePaths.IsSameOrInside(target, source)) return (source, target, UiText.WorkspaceTargetContains);
        return (source, target, null);
    }

    /// <summary>个人记录目录不能充当项目目录或拖入项目的文件。</summary>
    private bool OverlapsPersonalJournal(string path) => _personalJournalRoot is { } root &&
        (WorkspacePaths.IsSameOrInside(root, path) || WorkspacePaths.IsSameOrInside(path, root));

    /// <summary>同一次遍历收集锁检查、冲突判断和空间估算所需的文件及目录。</summary>
    private SourceWalk WalkSource(string source, WorkspaceTransferRequest request, CancellationToken ct)
    {
        var files = new List<SourceItem>();
        var all = new List<SourceItem>();
        var reparse = new List<string>();
        long total = 0;
        void AddEntry(string entry, string rel)
        {
            ct.ThrowIfCancellationRequested();
            bool isDir = Directory.Exists(entry);
            var info = isDir ? null : new FileInfo(entry);
            var item = new SourceItem(entry, rel, isDir, info?.Length ?? 0);
            all.Add(item);
            if (isDir)
            {
                if (_platform.IsReparsePoint(entry)) reparse.Add(rel);
                else Visit(entry, rel);
            }
            else
            {
                if (_platform.IsReparsePoint(entry)) reparse.Add(rel);
                else { files.Add(item); total += item.Length; }
            }
        }
        void Visit(string directory, string relative)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(entry);
                string rel = relative.Length == 0 ? name : Path.Combine(relative, name);
                if (relative.Length == 0 && ShouldSkipSourceRootEntry(name, request.SourceContainsMetadata)) continue;
                AddEntry(entry, rel);
            }
        }
        if (request.SourceItemPath != null)
        {
            string item = WorkspacePaths.Normalize(request.SourceItemPath);
            AddEntry(item, Path.GetFileName(item));
        }
        else Visit(source, "");
        if (reparse.Count > 0)
            return new SourceWalk(files, all, total, string.Format(UiText.WorkspaceReparsePoint, string.Join("\n", reparse)));
        return new SourceWalk(files, all, total, null);
    }

    /// <summary>合并同名目录，逐项核对其内容。即使目标现在为空，也要检查这批来源是否会互相覆盖。</summary>
    private List<WorkspaceConflict> CollectConflicts(IReadOnlyList<SourceItem> entries, string target,
        WorkspaceTransferRequest request, WorkspaceBatchTargets? batch, CancellationToken ct)
    {
        var conflicts = new List<WorkspaceConflict>();
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in entries)
        {
            ct.ThrowIfCancellationRequested();
            string relative = item.RelativePath;
            batch?.Reserve(relative, item.IsDirectory, conflicts);
            if (skipped.Contains(Path.GetDirectoryName(relative) ?? ""))
            {
                if (item.IsDirectory) skipped.Add(relative);
                continue;
            }
            string path = Path.Combine(target, relative);
            if (_platform.IsReparsePoint(path))
                throw new IOException(string.Format(UiText.WorkspaceReparsePoint, path));
            bool directory = Directory.Exists(path);
            bool reserved = IsReservedTarget(relative, request);
            if (!directory && !File.Exists(path) && !reserved) continue;
            if (item.IsDirectory && directory && !reserved) continue;
            if (item.IsDirectory) skipped.Add(relative);
            conflicts.Add(reserved ? new(relative, WorkspaceConflictKind.Reserved) :
                WorkspaceConflict.Existing(relative, item.FullPath, item.IsDirectory, path, directory, _platform, ct));
        }
        return conflicts;
    }

    /// <summary>使用最新目录状态分配唯一名称，并将每次覆盖限定在用户看到并同意的冲突项里。</summary>
    private PlanBuild BuildOperations(string source, string target, WorkspaceTransferRequest request, CancellationToken ct)
    {
        var operations = new List<PlannedOperation>();
        var reservedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int fileCount = 0, skipped = 0;
        long totalBytes = 0;

        void HandleEntry(string entry, string sourceRel, string targetRel)
        {
            ct.ThrowIfCancellationRequested();
            bool sourceIsDir = Directory.Exists(entry);
            if (_platform.IsReparsePoint(entry))
                throw new InvalidOperationException(string.Format(UiText.WorkspaceReparsePoint, sourceRel));
            string targetPath = Path.Combine(target, targetRel);
            if (_platform.IsReparsePoint(targetPath))
                throw new IOException(string.Format(UiText.WorkspaceReparsePoint, targetPath));
            bool targetIsDir = Directory.Exists(targetPath);
            bool targetIsFile = File.Exists(targetPath);
            bool reserved = IsReservedTarget(targetRel, request);
            bool conflict = targetIsDir || targetIsFile;

            // 普通目录只合并，不覆盖子树；保留目录即便暂时不存在也不能写入。
            bool needsChoice = reserved || conflict && !(sourceIsDir && targetIsDir);
            WorkspaceConflict? overwrite = null;
            if (needsChoice)
            {
                if (request.Conflicts == WorkspaceConflictChoice.Skip || reserved && request.Conflicts != WorkspaceConflictChoice.Rename)
                {
                    int count = sourceIsDir ? CountSourceFiles(entry, ct) : 1;
                    skipped += Math.Max(count, 1);
                    return;
                }
                if (request.Conflicts == WorkspaceConflictChoice.Rename)
                {
                    string parent = Path.GetDirectoryName(targetPath)!;
                    targetRel = UniqueTargetName(parent, reserved ? "_" + targetRel : targetRel, sourceIsDir, reservedTargets);
                }
                else
                {
                    overwrite = WorkspaceConflict.Existing(targetRel, entry, sourceIsDir, targetPath, targetIsDir, _platform, ct);
                    if (request.Conflicts != WorkspaceConflictChoice.Overwrite || request.ApprovedOverwrites?.Contains(overwrite) != true)
                        throw new IOException(UiText.WorkspaceConflictChanged);
                }
            }
            if (!reservedTargets.Add(targetRel)) throw new IOException(UiText.WorkspaceConflictChanged);
            operations.Add(new PlannedOperation(sourceRel, targetRel, sourceIsDir, overwrite));
            if (sourceIsDir)
            {
                Visit(entry, sourceRel, targetRel);
                return;
            }
            fileCount++;
            totalBytes += new FileInfo(entry).Length;
        }

        void Visit(string sourceDir, string sourceRelative, string targetRelative)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string entry in Directory.EnumerateFileSystemEntries(sourceDir).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(entry);
                string sourceRel = sourceRelative.Length == 0 ? name : Path.Combine(sourceRelative, name);
                if (sourceRelative.Length == 0 && ShouldSkipSourceRootEntry(name, request.SourceContainsMetadata)) continue;
                string targetRel = targetRelative.Length == 0 ? name : Path.Combine(targetRelative, name);
                HandleEntry(entry, sourceRel, targetRel);
            }
        }
        if (request.SourceItemPath != null)
        {
            string item = WorkspacePaths.Normalize(request.SourceItemPath);
            string name = Path.GetFileName(item);
            HandleEntry(item, name, name);
        }
        else Visit(source, "", "");
        return new PlanBuild(operations, fileCount, skipped, totalBytes);
    }

    /// <summary>同时避开磁盘上的名称和本次操作已预留的名称。</summary>
    private static string UniqueTargetName(string targetDirectory, string targetRelative, bool directory, HashSet<string> reserved)
    {
        string fileName = Path.GetFileName(targetRelative);
        string parentRel = Path.GetDirectoryName(targetRelative) ?? "";
        string stem = directory ? fileName : Path.GetFileNameWithoutExtension(fileName);
        string extension = directory ? "" : Path.GetExtension(fileName);
        for (int index = 1; index < 100_000; index++)
        {
            string candidateName = $"{stem} ({index}){extension}";
            string candidateRel = parentRel.Length == 0 ? candidateName : Path.Combine(parentRel, candidateName);
            if (reserved.Contains(candidateRel)) continue;
            string candidatePath = Path.Combine(targetDirectory, candidateName);
            if (File.Exists(candidatePath) || Directory.Exists(candidatePath)) continue;
            return candidateRel;
        }
        throw new IOException(UiText.WorkspaceRenameFailed);
    }

    /// <summary>跳过目录时也要计入源文件总数，且不能跟随目录链接。</summary>
    private int CountSourceFiles(string directory, CancellationToken ct)
    {
        int count = 0;
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            ct.ThrowIfCancellationRequested();
            if (_platform.IsReparsePoint(entry)) throw new IOException(string.Format(UiText.WorkspaceReparsePoint, entry));
            count += Directory.Exists(entry) ? CountSourceFiles(entry, ct) : 1;
        }
        return count;
    }

    /// <summary>规划、执行和收尾都跳过公共配置及其他事务留下的目录。</summary>
    private static bool ShouldSkipSourceRootEntry(string name, bool containsMetadata) =>
        containsMetadata && string.Equals(name, WorkspacePaths.MetadataFolderName, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(WorkspacePaths.TransactionPrefix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(WorkspacePaths.UndoPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>公共目录的元数据和任何目录中的事务根都不能当作普通文件覆盖。</summary>
    private static bool IsReservedTarget(string targetRelative, WorkspaceTransferRequest request)
    {
        if (targetRelative.Contains(Path.DirectorySeparatorChar)) return false;
        if (targetRelative.StartsWith(WorkspacePaths.TransactionPrefix, StringComparison.OrdinalIgnoreCase) ||
            targetRelative.StartsWith(WorkspacePaths.UndoPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        return request.TargetIsPublicRoot &&
               string.Equals(targetRelative, WorkspacePaths.MetadataFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按卷标识决定能否直接移动原文件。</summary>
    private bool IsSameVolume(string source, string target) =>
        string.Equals(_platform.GetVolumeIdentity(source), _platform.GetVolumeIdentity(target), StringComparison.OrdinalIgnoreCase);

    /// <summary>预检出错时不保留可执行的项目。</summary>
    private static WorkspaceTransferPlan EmptyPlan(WorkspaceTransferRequest request, string error) =>
        new(request.SourceRoot, request.TargetRoot, request.Mode, [], 0, 0, false, [], error);

    private sealed record SourceItem(string FullPath, string RelativePath, bool IsDirectory, long Length);
    private sealed record SourceWalk(IReadOnlyList<SourceItem> Files, IReadOnlyList<SourceItem> All, long TotalBytes, string? Error);
    private sealed record PlannedOperation(string SourceRelative, string TargetRelative, bool IsDirectory, WorkspaceConflict? Overwrite);
    private sealed record PlanBuild(IReadOnlyList<PlannedOperation> Operations, int FileCount, int Skipped, long TotalBytes);
}
