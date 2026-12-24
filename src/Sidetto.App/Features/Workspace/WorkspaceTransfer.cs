// 文件职责：规划并执行同卷/跨卷迁移事务，处理冲突、校验、undo、回滚与异常恢复。
using System.Security.Cryptography;
using System.Text.Json;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal enum WorkspaceTransferMode { Move, Copy }
internal enum WorkspaceConflictChoice { Skip, Overwrite, Rename, Cancel }
internal enum WorkspaceConflictKind { FileExists, DirectoryExists, FileVsDirectory, DirectoryVsFile }
internal enum WorkspaceTransferOutcome { Succeeded, Canceled, Failed, RolledBack, RollbackFailed }

internal sealed record WorkspaceConflict(string RelativePath, WorkspaceConflictKind Kind);
internal sealed record WorkspaceProgress(string Phase, int Completed, int Total, long BytesDone, long BytesTotal, string CurrentPath);
internal sealed record WorkspaceLockedFile(string Path, IReadOnlyList<string> Processes);

internal sealed record WorkspaceTransferRequest(
    string SourceRoot,
    string TargetRoot,
    WorkspaceTransferMode Mode,
    WorkspaceConflictChoice Conflicts,
    bool SourceContainsMetadata = false,
    bool TargetIsPublicRoot = false,
    Action? CommitConfig = null,
    string? ConfigPath = null,
    string? SourceItemPath = null);

internal sealed record WorkspaceTransferPlan(
    string SourceRoot,
    string TargetRoot,
    WorkspaceTransferMode Mode,
    IReadOnlyList<WorkspaceConflict> Conflicts,
    long TotalBytes,
    int FileCount,
    bool IsSameVolume,
    IReadOnlyList<WorkspaceLockedFile> LockedFiles,
    string? Error)
{
    internal bool HasConflicts => Conflicts.Count > 0;
    internal bool BlockedByLocks => LockedFiles.Count > 0;
}

internal sealed record WorkspaceTransferResult(
    WorkspaceTransferOutcome Outcome,
    int MovedOrCopied,
    int Skipped,
    IReadOnlyList<string> LockedFiles,
    IReadOnlyList<string> RollbackResidue,
    string? Error);

internal sealed class WorkspaceTransferEngine
{
    private readonly IWorkspacePlatform _platform;
    private readonly IWorkspaceLockInspector _locks;
    private readonly Action<string, LogLevel> _log;
    private readonly string? _journalRoot;
    private readonly string? _publicRoot;
    private readonly Func<string?>? _journalRootProvider;
    private readonly Func<string?>? _publicRootProvider;

    internal WorkspaceTransferEngine(IWorkspacePlatform platform, IWorkspaceLockInspector locks,
        Action<string, LogLevel> log, string? journalRoot = null, string? publicRoot = null,
        Func<string?>? journalRootProvider = null, Func<string?>? publicRootProvider = null)
    {
        _platform = platform;
        _locks = locks;
        _log = log;
        _journalRoot = journalRoot;
        _publicRoot = publicRoot;
        _journalRootProvider = journalRootProvider;
        _publicRootProvider = publicRootProvider;
    }

    /// <summary>测试注入点：phase 为 copy/commit/undo/config/cleanup/rollback 等阶段名。</summary>
    internal Func<string, string, Exception?>? FaultInjector { get; set; }

    internal string? PublicRoot => _publicRoot ?? _publicRootProvider?.Invoke();
    private string? JournalRoot => _journalRoot ?? _journalRootProvider?.Invoke();

    internal async Task<WorkspaceTransferPlan> PlanAsync(WorkspaceTransferRequest request, CancellationToken cancellationToken = default) =>
        await Task.Run(() => PlanCore(request, cancellationToken), cancellationToken).ConfigureAwait(false);

    internal async Task<WorkspaceTransferResult> ExecuteAsync(WorkspaceTransferRequest request,
        IProgress<WorkspaceProgress>? progress, CancellationToken cancellationToken = default) =>
        await Task.Run(() => ExecuteCore(request, progress, cancellationToken), cancellationToken).ConfigureAwait(false);

    internal WorkspaceTransferPlan PlanCore(WorkspaceTransferRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var (source, target, error) = ValidateRoots(request);
            if (error != null) return EmptyPlan(request, error);
            if (request.Conflicts == WorkspaceConflictChoice.Cancel)
                return EmptyPlan(request, UiText.WorkspaceConflictCanceled);
            var walk = WalkSource(source, request, cancellationToken);
            if (walk.Error != null) return EmptyPlan(request, walk.Error);
            var conflicts = CollectConflicts(source, target, request, cancellationToken);
            var lockedFiles = Array.Empty<WorkspaceLockedFile>();
            if (walk.Files.Count > 0)
            {
                var found = _locks.FindLockedAsync(walk.Files.Select(item => item.FullPath).ToArray(), cancellationToken)
                    .GetAwaiter().GetResult();
                lockedFiles = found.Select(item => new WorkspaceLockedFile(item.Path, item.Processes)).ToArray();
            }
            bool sameVolume = IsSameVolume(source, target);
            bool needsCopy = request.Mode == WorkspaceTransferMode.Copy || !sameVolume;
            if (needsCopy && _platform.IsDriveReady(target))
            {
                long available = _platform.GetAvailableFreeSpace(target);
                if (available > 0 && walk.TotalBytes > available)
                    return new(source, target, request.Mode, conflicts, walk.TotalBytes, walk.Files.Count, sameVolume,
                        lockedFiles, string.Format(UiText.WorkspaceDiskSpace, target, walk.TotalBytes, available));
            }
            return new(source, target, request.Mode, conflicts, walk.TotalBytes, walk.Files.Count, sameVolume,
                lockedFiles, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
        {
            return EmptyPlan(request, ex.Message);
        }
    }

    internal WorkspaceTransferResult ExecuteCore(WorkspaceTransferRequest request,
        IProgress<WorkspaceProgress>? progress, CancellationToken cancellationToken = default)
    {
        string source = "", target = "";
        try
        {
            var (validatedSource, validatedTarget, error) = ValidateRoots(request);
            if (error != null) return Failed(0, 0, error);
            source = validatedSource;
            target = validatedTarget;
            if (request.Conflicts == WorkspaceConflictChoice.Cancel)
                return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceConflictCanceled);
            if (_platform.IsReparsePoint(source) || _platform.IsReparsePoint(target))
                return Failed(0, 0, UiText.WorkspaceReparsePoint);

            bool targetExists = Directory.Exists(target);
            if (File.Exists(target)) return Failed(0, 0, UiText.WorkspaceTargetIsFile);
            bool sameVolume = IsSameVolume(source, target);
            bool staged = request.Mode == WorkspaceTransferMode.Copy || !sameVolume;
            string id = Guid.NewGuid().ToString("N");
            string transactionDirectory = Path.Combine(target, WorkspacePaths.TransactionPrefix + id);
            string stagingDirectory = Path.Combine(transactionDirectory, "staged");
            string rollbackDirectory = Path.Combine(transactionDirectory, "rollback");
            string? undoDirectory = request.Mode == WorkspaceTransferMode.Move && !sameVolume
                ? Path.Combine(source, WorkspacePaths.UndoPrefix + id) : null;

            if (!targetExists) Directory.CreateDirectory(target);
            var build = BuildOperations(source, target, request, cancellationToken);
            if (build.Error != null) return Failed(0, 0, build.Error);
            var journal = new WorkspaceJournal
            {
                Id = id,
                SourceRoot = source,
                TargetRoot = target,
                StagingDirectory = staged ? stagingDirectory : null,
                RollbackDirectory = rollbackDirectory,
                UndoDirectory = undoDirectory,
                ConfigPath = request.ConfigPath,
                Mode = request.Mode,
            };
            Directory.CreateDirectory(transactionDirectory);
            if (staged) Directory.CreateDirectory(stagingDirectory);
            Directory.CreateDirectory(rollbackDirectory);
            if (undoDirectory != null) Directory.CreateDirectory(undoDirectory);
            string? journalPath = JournalPath(id);
            try { PersistJournal(journalPath, journal); }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or System.Security.SecurityException) && journalPath != null)
            {
                // 普通权限窗口无法写入公共元数据时，把事务日志降级保存在目标事务目录，仍可完成进程内回滚。
                journalPath = Path.Combine(transactionDirectory, "journal.json");
                PersistJournal(journalPath, journal);
                _log(string.Format(UiText.WorkspaceCleanupWarning, target, ex.Message), LogLevel.Warning);
            }

            int completed = 0;
            try
            {
                int total = Math.Max(1, build.Operations.Count);
                if (staged)
                    ExecuteStaged(request, build, source, target, stagingDirectory, rollbackDirectory, undoDirectory,
                        journal, journalPath, progress, ref completed, total, cancellationToken);
                else
                    ExecuteSameVolumeMove(request, build, source, target, rollbackDirectory,
                        journal, journalPath, progress, ref completed, total, cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                ThrowFault("before-config", target);
                request.CommitConfig?.Invoke();
                journal.Committed = true;
                try { PersistJournal(journalPath, journal); }
                catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
                {
                    _log(string.Format(UiText.WorkspaceCleanupWarning, target, ex.Message), LogLevel.Warning);
                }
                try
                {
                    ThrowFault("cleanup", transactionDirectory);
                    DeleteDirectoryIfExists(transactionDirectory);
                    if (undoDirectory != null) DeleteDirectoryIfExists(undoDirectory);
                    if (request.Mode == WorkspaceTransferMode.Move)
                    {
                        if (request.SourceItemPath != null) DeleteEmptySourceItem(request.SourceItemPath);
                        else DeleteEmptySourceDirectories(source, request.SourceContainsMetadata);
                    }
                    DeleteJournal(journalPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && WorkspaceConfigStore.IsRecoverable(ex))
                {
                    _log(string.Format(UiText.WorkspaceCleanupWarning, target, ex.Message), LogLevel.Warning);
                }
                return new(WorkspaceTransferOutcome.Succeeded, build.FileCount - build.Skipped, build.Skipped, [], [], null);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException
                or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception
                or ArgumentException or NotSupportedException or PathTooLongException)
            {
                var residue = new List<string>();
                bool rollbackFailed = !Rollback(journal, journalPath, residue, cancellationToken: CancellationToken.None);
                if (rollbackFailed)
                {
                    string message = string.Format(UiText.WorkspaceRollbackFailed, target, string.Join("\n", residue));
                    _log(message, LogLevel.Error);
                    return new(WorkspaceTransferOutcome.RollbackFailed, 0, 0,
                        CollectLockedFromException(ex, build), residue, message);
                }
                journal.Committed = false;
                PersistJournal(journalPath, journal);
                DeleteDirectoryIfExists(transactionDirectory);
                if (undoDirectory != null) DeleteDirectoryIfExists(undoDirectory);
                DeleteJournal(journalPath);
                bool canceled = ex is OperationCanceledException;
                string errorMessage = canceled ? UiText.WorkspaceMoveCanceledRolledBack
                    : string.Format(UiText.WorkspaceMoveFailedRolledBack, ex.Message);
                return new(canceled ? WorkspaceTransferOutcome.Canceled : WorkspaceTransferOutcome.RolledBack,
                    0, build.Skipped, CollectLockedFromException(ex, build), [], errorMessage);
            }
        }
        catch (OperationCanceledException)
        {
            return new(WorkspaceTransferOutcome.Canceled, 0, 0, [], [], UiText.WorkspaceMoveCanceledRolledBack);
        }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
        {
            string message = string.Format(UiText.WorkspaceMoveFailedRolledBack, ex.Message);
            _log(message, LogLevel.Error);
            return Failed(0, 0, message);
        }
    }

    private void ExecuteSameVolumeMove(WorkspaceTransferRequest request, PlanBuild build, string source, string target,
        string rollbackDirectory, WorkspaceJournal journal, string? journalPath, IProgress<WorkspaceProgress>? progress,
        ref int completed, int total, CancellationToken ct)
    {
        foreach (var op in build.Operations)
        {
            ct.ThrowIfCancellationRequested();
            string sourcePath = Path.Combine(source, op.SourceRelative);
            string targetPath = Path.Combine(target, op.TargetRelative);
            progress?.Report(new(UiText.WorkspacePhaseMoving, completed, total, 0, 0, op.SourceRelative));
            if (op.IsDirectory)
            {
                PrepareOverwrite(op, targetPath, rollbackDirectory, journal, journalPath);
                if (!Directory.Exists(targetPath))
                {
                    Directory.CreateDirectory(targetPath);
                    Record(journal, journalPath, new JournalOperation { Kind = "dir-created", TargetPath = targetPath });
                }
                completed++;
                continue;
            }
            PrepareOverwrite(op, targetPath, rollbackDirectory, journal, journalPath);
            ThrowFault("commit", op.SourceRelative);
            EnsureParent(targetPath);
            if (!File.Exists(sourcePath)) throw new FileNotFoundException(UiText.WorkspaceSourceMissing, sourcePath);
            File.Move(sourcePath, targetPath);
            Record(journal, journalPath, new JournalOperation
            {
                Kind = "source-moved-target", SourcePath = sourcePath, TargetPath = targetPath,
            });
            completed++;
            progress?.Report(new(UiText.WorkspacePhaseMoving, completed, total, 0, 0, op.SourceRelative));
        }
    }

    private void ExecuteStaged(WorkspaceTransferRequest request, PlanBuild build, string source, string target,
        string stagingDirectory, string rollbackDirectory, string? undoDirectory, WorkspaceJournal journal,
        string? journalPath, IProgress<WorkspaceProgress>? progress, ref int completed, int total, CancellationToken ct)
    {
        var files = build.Operations.Where(op => !op.IsDirectory).ToArray();
        long bytesDone = 0, bytesTotal = build.TotalBytes;
        int copied = 0;
        string phase = request.Mode == WorkspaceTransferMode.Copy ? UiText.WorkspacePhaseCopying : UiText.WorkspacePhaseCopyingMove;
        foreach (var op in files)
        {
            ct.ThrowIfCancellationRequested();
            ThrowFault("copy", op.SourceRelative);
            string sourcePath = Path.Combine(source, op.SourceRelative);
            string stagedPath = Path.Combine(stagingDirectory, op.SourceRelative);
            EnsureParent(stagedPath);
            long length = CopyAndVerify(sourcePath, stagedPath, ct, chunk =>
            {
                bytesDone += chunk;
                progress?.Report(new(phase, copied, files.Length, bytesDone, bytesTotal, op.SourceRelative));
            });
            copied++;
            completed++;
            progress?.Report(new(phase, copied, files.Length, bytesDone, bytesTotal, op.SourceRelative));
        }
        ThrowFault("after-copy", target);
        ct.ThrowIfCancellationRequested();

        foreach (var op in build.Operations)
        {
            ct.ThrowIfCancellationRequested();
            string targetPath = Path.Combine(target, op.TargetRelative);
            if (op.IsDirectory)
            {
                PrepareOverwrite(op, targetPath, rollbackDirectory, journal, journalPath);
                if (!Directory.Exists(targetPath))
                {
                    Directory.CreateDirectory(targetPath);
                    Record(journal, journalPath, new JournalOperation { Kind = "dir-created", TargetPath = targetPath });
                }
                continue;
            }
            PrepareOverwrite(op, targetPath, rollbackDirectory, journal, journalPath);
            ThrowFault("commit", op.TargetRelative);
            EnsureParent(targetPath);
            string stagedPath = Path.Combine(stagingDirectory, op.SourceRelative);
            if (!File.Exists(stagedPath)) throw new FileNotFoundException(UiText.WorkspaceStageMissing, stagedPath);
            File.Move(stagedPath, targetPath);
            Record(journal, journalPath, new JournalOperation
            {
                Kind = "target-file-committed", TargetPath = targetPath,
            });
        }

        if (request.Mode == WorkspaceTransferMode.Move && undoDirectory != null)
        {
            foreach (var op in files)
            {
                ct.ThrowIfCancellationRequested();
                ThrowFault("undo", op.SourceRelative);
                string sourcePath = Path.Combine(source, op.SourceRelative);
                string undoPath = Path.Combine(undoDirectory, op.SourceRelative);
                EnsureParent(undoPath);
                if (!File.Exists(sourcePath)) throw new FileNotFoundException(UiText.WorkspaceFileGone, sourcePath);
                File.Move(sourcePath, undoPath);
                Record(journal, journalPath, new JournalOperation
                {
                    Kind = "source-moved-undo", SourcePath = sourcePath, UndoPath = undoPath,
                });
            }
            ThrowFault("after-undo", source);
        }
    }

    private void PrepareOverwrite(PlannedOperation op, string targetPath, string rollbackDirectory,
        WorkspaceJournal journal, string? journalPath)
    {
        if (!op.OverwriteTarget) return;
        bool exists = File.Exists(targetPath) || Directory.Exists(targetPath);
        if (!exists) return;
        string backupPath = Path.Combine(rollbackDirectory, op.TargetRelative);
        EnsureParent(backupPath);
        if (File.Exists(backupPath) || Directory.Exists(backupPath))
            throw new IOException(string.Format(UiText.WorkspaceBackupConflict, backupPath));
        MovePath(targetPath, backupPath);
        Record(journal, journalPath, new JournalOperation
        {
            Kind = "target-backed-up", TargetPath = targetPath, BackupPath = backupPath,
        });
    }

    private static long CopyAndVerify(string sourcePath, string destinationPath, CancellationToken ct, Action<long> progressed)
    {
        string sourceHash, destinationHash;
        long length = 0;
        const int bufferSize = 128 * 1024;
        byte[] buffer = new byte[bufferSize];
        using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
        using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.SequentialScan))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
                length += read;
                progressed(read);
            }
            output.Flush(flushToDisk: true);
            sourceHash = Convert.ToHexString(hash.GetHashAndReset());
        }
        using (var verify = new FileStream(destinationPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            int read;
            while ((read = verify.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            destinationHash = Convert.ToHexString(hash.GetHashAndReset());
        }
        if (!string.Equals(sourceHash, destinationHash, StringComparison.Ordinal))
            throw new IOException(string.Format(UiText.WorkspaceVerifyFailed, sourcePath));
        return length;
    }

    private (string Source, string Target, string? Error) ValidateRoots(WorkspaceTransferRequest request)
    {
        if (!WorkspacePaths.IsSupportedLocalPath(request.SourceRoot) || !WorkspacePaths.IsSupportedLocalPath(request.TargetRoot))
            return ("", "", UiText.WorkspacePathUnsupported);
        string target = WorkspacePaths.Normalize(request.TargetRoot);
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
                if (relative.Length == 0 && ShouldSkipSourceRootEntry(name, request)) continue;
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

    private List<WorkspaceConflict> CollectConflicts(string source, string target, WorkspaceTransferRequest request, CancellationToken ct)
    {
        var conflicts = new List<WorkspaceConflict>();
        if (!Directory.Exists(target)) return conflicts;
        void CheckEntry(string entry, string name, string rel, string targetDir)
        {
            ct.ThrowIfCancellationRequested();
            bool sourceIsDir = Directory.Exists(entry);
            string targetEntry = Path.Combine(targetDir, name);
            bool targetIsDir = Directory.Exists(targetEntry);
            bool targetIsFile = File.Exists(targetEntry);
            if (!targetIsDir && !targetIsFile) return;
            if (IsReservedTarget(rel, request))
            {
                WorkspaceConflictKind reservedKind = sourceIsDir
                    ? targetIsDir ? WorkspaceConflictKind.DirectoryExists : WorkspaceConflictKind.DirectoryVsFile
                    : targetIsDir ? WorkspaceConflictKind.FileVsDirectory : WorkspaceConflictKind.FileExists;
                conflicts.Add(new(rel, reservedKind));
                return;
            }
            if (sourceIsDir && targetIsDir)
            {
                Visit(entry, targetEntry, rel);
                return;
            }
            WorkspaceConflictKind kind = sourceIsDir
                ? WorkspaceConflictKind.DirectoryVsFile
                : targetIsDir ? WorkspaceConflictKind.FileVsDirectory : WorkspaceConflictKind.FileExists;
            conflicts.Add(new(rel, kind));
        }
        void Visit(string sourceDir, string targetDir, string relative)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string entry in Directory.EnumerateFileSystemEntries(sourceDir).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(entry);
                string rel = relative.Length == 0 ? name : Path.Combine(relative, name);
                if (relative.Length == 0 && ShouldSkipSourceRootEntry(name, request)) continue;
                CheckEntry(entry, name, rel, targetDir);
            }
        }
        if (request.SourceItemPath != null)
        {
            string item = WorkspacePaths.Normalize(request.SourceItemPath);
            CheckEntry(item, Path.GetFileName(item), Path.GetFileName(item), target);
        }
        else Visit(source, target, "");
        return conflicts;
    }

    private PlanBuild BuildOperations(string source, string target, WorkspaceTransferRequest request, CancellationToken ct)
    {
        var operations = new List<PlannedOperation>();
        var reservedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int fileCount = 0, skipped = 0;
        long totalBytes = 0;

        void AddDirectory(string targetRelative, bool overwrite)
        {
            if (operations.Any(op => op.IsDirectory && string.Equals(op.TargetRelative, targetRelative, StringComparison.OrdinalIgnoreCase)))
                return;
            operations.Add(new PlannedOperation("", targetRelative, true, overwrite));
        }

        void HandleEntry(string entry, string sourceRel, string targetRel)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(entry);
            bool sourceIsDir = Directory.Exists(entry);
            if (_platform.IsReparsePoint(entry))
                throw new InvalidOperationException(string.Format(UiText.WorkspaceReparsePoint, sourceRel));
            string targetPath = Path.Combine(target, targetRel);
            bool targetIsDir = Directory.Exists(targetPath);
            bool targetIsFile = File.Exists(targetPath);
            bool reserved = IsReservedTarget(targetRel, request);
            bool conflict = targetIsDir || targetIsFile;

            if (reserved && conflict && request.Conflicts != WorkspaceConflictChoice.Rename)
            {
                int count = sourceIsDir ? CountSourceFiles(entry, ct) : 1;
                fileCount += count;
                skipped += count;
                return;
            }
            if (reserved && conflict && sourceIsDir)
            {
                string parentTargetRelReserved = Path.GetDirectoryName(targetRel) ?? "";
                string parentTargetDirReserved = parentTargetRelReserved.Length == 0 ? target : Path.Combine(target, parentTargetRelReserved);
                string renamedReserved = UniqueTargetName(parentTargetDirReserved, targetRel, true, reservedTargets);
                AddDirectory(renamedReserved, false);
                reservedTargets.Add(renamedReserved);
                Visit(entry, Path.Combine(target, renamedReserved), sourceRel, renamedReserved);
                return;
            }
            if (reserved && conflict)
            {
                string parentTargetRelReserved = Path.GetDirectoryName(targetRel) ?? "";
                string parentTargetDirReserved = parentTargetRelReserved.Length == 0 ? target : Path.Combine(target, parentTargetRelReserved);
                string renamedReserved = UniqueTargetName(parentTargetDirReserved, targetRel, false, reservedTargets);
                reservedTargets.Add(renamedReserved);
                operations.Add(new PlannedOperation(sourceRel, renamedReserved, false, false));
                fileCount++;
                totalBytes += new FileInfo(entry).Length;
                return;
            }

            if (sourceIsDir)
            {
                if (conflict && targetIsFile)
                {
                    if (request.Conflicts == WorkspaceConflictChoice.Skip)
                    {
                        skipped += CountSourceFiles(entry, ct);
                        return;
                    }
                    if (request.Conflicts == WorkspaceConflictChoice.Rename)
                    {
                        string parentTargetRel = Path.GetDirectoryName(targetRel) ?? "";
                        string parentTargetDir = parentTargetRel.Length == 0 ? target : Path.Combine(target, parentTargetRel);
                        string renamed = UniqueTargetName(parentTargetDir, targetRel, true, reservedTargets);
                        AddDirectory(renamed, false);
                        reservedTargets.Add(renamed);
                        Visit(entry, Path.Combine(target, renamed), sourceRel, renamed);
                        return;
                    }
                    AddDirectory(targetRel, true);
                    Visit(entry, targetPath, sourceRel, targetRel);
                    return;
                }
                if (conflict && targetIsDir)
                {
                    AddDirectory(targetRel, false);
                    Visit(entry, targetPath, sourceRel, targetRel);
                    return;
                }
                AddDirectory(targetRel, false);
                reservedTargets.Add(targetRel);
                Visit(entry, targetPath, sourceRel, targetRel);
                return;
            }

            var info = new FileInfo(entry);
            fileCount++;
            totalBytes += info.Length;
            if (!conflict)
            {
                operations.Add(new PlannedOperation(sourceRel, targetRel, false, false));
                return;
            }
            if (request.Conflicts == WorkspaceConflictChoice.Skip)
            {
                skipped++;
                return;
            }
            if (request.Conflicts == WorkspaceConflictChoice.Rename)
            {
                string parentTargetRel = Path.GetDirectoryName(targetRel) ?? "";
                string parentTargetDir = parentTargetRel.Length == 0 ? target : Path.Combine(target, parentTargetRel);
                string renamed = UniqueTargetName(parentTargetDir, targetRel, false, reservedTargets);
                reservedTargets.Add(renamed);
                operations.Add(new PlannedOperation(sourceRel, renamed, false, false));
                return;
            }
            operations.Add(new PlannedOperation(sourceRel, targetRel, false, true));
        }

        void Visit(string sourceDir, string targetDir, string sourceRelative, string targetRelative)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string entry in Directory.EnumerateFileSystemEntries(sourceDir).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(entry);
                string sourceRel = sourceRelative.Length == 0 ? name : Path.Combine(sourceRelative, name);
                if (sourceRelative.Length == 0 && ShouldSkipSourceRootEntry(name, request)) continue;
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
        else Visit(source, target, "", "");
        return new PlanBuild(operations, fileCount, skipped, totalBytes, null);
    }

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

    private static int CountSourceFiles(string directory, CancellationToken ct)
    {
        int count = 0;
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            count++;
        }
        return count;
    }

    private static bool ShouldSkipSourceRootEntry(string name, WorkspaceTransferRequest request) =>
        request.SourceContainsMetadata && string.Equals(name, WorkspacePaths.MetadataFolderName, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(WorkspacePaths.TransactionPrefix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(WorkspacePaths.UndoPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsReservedTarget(string targetRelative, WorkspaceTransferRequest request)
    {
        if (targetRelative.Contains(Path.DirectorySeparatorChar)) return false;
        if (targetRelative.StartsWith(WorkspacePaths.TransactionPrefix, StringComparison.OrdinalIgnoreCase) ||
            targetRelative.StartsWith(WorkspacePaths.UndoPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        return request.TargetIsPublicRoot &&
               string.Equals(targetRelative, WorkspacePaths.MetadataFolderName, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSameVolume(string source, string target) =>
        string.Equals(_platform.GetVolumeIdentity(source), _platform.GetVolumeIdentity(target), StringComparison.OrdinalIgnoreCase);

    internal string? JournalPath(string id)
    {
        string? root = JournalRoot;
        return string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root!, id + ".json");
    }

    private static void PersistJournal(string? path, WorkspaceJournal journal)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private static void DeleteJournal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex)) { }
    }

    private static void Record(WorkspaceJournal journal, string? journalPath, JournalOperation operation)
    {
        journal.Operations.Add(operation);
        PersistJournal(journalPath, journal);
    }

    private bool Rollback(WorkspaceJournal journal, string? journalPath, List<string> residue,
        CancellationToken cancellationToken = default)
    {
        bool ok = true;
        for (int index = journal.Operations.Count - 1; index >= 0; index--)
        {
            var op = journal.Operations[index];
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (op.Kind)
                {
                    case "target-file-committed":
                        if (op.TargetPath != null && File.Exists(op.TargetPath)) File.Delete(op.TargetPath);
                        break;
                    case "source-moved-target":
                        if (op.TargetPath != null && op.SourcePath != null && File.Exists(op.TargetPath))
                        {
                            EnsureParent(op.SourcePath);
                            if (File.Exists(op.SourcePath)) { residue.Add(op.SourcePath); ok = false; }
                            else File.Move(op.TargetPath, op.SourcePath);
                        }
                        break;
                    case "source-moved-undo":
                        if (op.UndoPath != null && op.SourcePath != null && File.Exists(op.UndoPath))
                        {
                            EnsureParent(op.SourcePath);
                            if (File.Exists(op.SourcePath)) { residue.Add(op.SourcePath); ok = false; }
                            else File.Move(op.UndoPath, op.SourcePath);
                        }
                        break;
                    case "target-backed-up":
                        if (op.BackupPath != null && op.TargetPath != null &&
                            (File.Exists(op.BackupPath) || Directory.Exists(op.BackupPath)))
                        {
                            if (File.Exists(op.TargetPath) || Directory.Exists(op.TargetPath)) { residue.Add(op.TargetPath); ok = false; }
                            else { EnsureParent(op.TargetPath); MovePath(op.BackupPath, op.TargetPath); }
                        }
                        break;
                    case "dir-created":
                        if (op.TargetPath != null && Directory.Exists(op.TargetPath) &&
                            !Directory.EnumerateFileSystemEntries(op.TargetPath).Any())
                            Directory.Delete(op.TargetPath);
                        break;
                }
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            {
                residue.Add(op.TargetPath ?? op.SourcePath ?? op.UndoPath ?? journal.Id);
                ok = false;
                _log(string.Format(UiText.WorkspaceRollbackOperationFailed, op.Kind, ex.Message), LogLevel.Error);
            }
        }
        return ok;
    }

    /// <summary>启动/加载时恢复未完成事务：已提交则清理，未提交则回滚。</summary>
    internal void RecoverPending(Action<string>? log = null)
    {
        string? journalRoot = JournalRoot;
        if (string.IsNullOrWhiteSpace(journalRoot) || !Directory.Exists(journalRoot)) return;
        foreach (string file in Directory.EnumerateFiles(journalRoot!, "*.json"))
        {
            try
            {
                var journal = JsonSerializer.Deserialize<WorkspaceJournal>(File.ReadAllText(file));
                if (journal == null || journal.Version != 1 || string.IsNullOrWhiteSpace(journal.SourceRoot) ||
                    string.IsNullOrWhiteSpace(journal.TargetRoot)) continue;
                bool committed = journal.Committed || ConfigPointsTo(journal.ConfigPath, journal.TargetRoot);
                if (committed)
                {
                    DeleteDirectoryIfExists(journal.StagingDirectory);
                    DeleteDirectoryIfExists(journal.RollbackDirectory);
                    DeleteDirectoryIfExists(journal.UndoDirectory);
                    if (journal.StagingDirectory != null) DeleteDirectoryIfExists(Path.GetDirectoryName(journal.StagingDirectory)!);
                    else if (journal.RollbackDirectory != null) DeleteDirectoryIfExists(Path.GetDirectoryName(journal.RollbackDirectory)!);
                    File.Delete(file);
                    log?.Invoke(string.Format(UiText.WorkspaceRecoveryCleaned, journal.TargetRoot));
                }
                else
                {
                    if (!ValidateJournalPaths(journal))
                    {
                        log?.Invoke(string.Format(UiText.WorkspaceRecoveryInvalid, file));
                        continue;
                    }
                    var residue = new List<string>();
                    if (Rollback(journal, file, residue))
                    {
                        DeleteDirectoryIfExists(journal.StagingDirectory);
                        DeleteDirectoryIfExists(journal.RollbackDirectory);
                        DeleteDirectoryIfExists(journal.UndoDirectory);
                        if (journal.StagingDirectory != null) DeleteDirectoryIfExists(Path.GetDirectoryName(journal.StagingDirectory)!);
                        else if (journal.RollbackDirectory != null) DeleteDirectoryIfExists(Path.GetDirectoryName(journal.RollbackDirectory)!);
                        File.Delete(file);
                        log?.Invoke(string.Format(UiText.WorkspaceRecoveryRolledBack, journal.TargetRoot));
                    }
                    else log?.Invoke(string.Format(UiText.WorkspaceRollbackFailed, journal.TargetRoot, string.Join("\n", residue)));
                }
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex) || ex is JsonException)
            {
                log?.Invoke(string.Format(UiText.WorkspaceRecoveryFailed, file, ex.Message));
            }
        }
    }

    private static bool ValidateJournalPaths(WorkspaceJournal journal)
    {
        static bool Under(string? path, string? root) =>
            !string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(root) &&
            WorkspacePaths.IsSameOrInside(root!, path!);
        bool targetTxnValid = journal.StagingDirectory == null || Under(journal.StagingDirectory, journal.TargetRoot);
        bool rollbackValid = Under(journal.RollbackDirectory, journal.TargetRoot);
        bool undoValid = journal.UndoDirectory == null ||
                         WorkspacePaths.IsSameOrInside(journal.SourceRoot, journal.UndoDirectory);
        if (!targetTxnValid || !rollbackValid || !undoValid) return false;
        foreach (var op in journal.Operations)
        {
            switch (op.Kind)
            {
                case "target-file-committed" or "dir-created":
                    if (!Under(op.TargetPath, journal.TargetRoot)) return false;
                    break;
                case "source-moved-target":
                    if (!Under(op.SourcePath, journal.SourceRoot) || !Under(op.TargetPath, journal.TargetRoot)) return false;
                    break;
                case "source-moved-undo":
                    if (!Under(op.SourcePath, journal.SourceRoot) || !Under(op.UndoPath, journal.UndoDirectory)) return false;
                    break;
                case "target-backed-up":
                    if (!Under(op.TargetPath, journal.TargetRoot) || !Under(op.BackupPath, journal.RollbackDirectory)) return false;
                    break;
            }
        }
        return true;
    }

    private static bool ConfigPointsTo(string? configPath, string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath)) return false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            if (document.RootElement.TryGetProperty("workspacePath", out var element) &&
                element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } path)
                return WorkspacePaths.EqualsPath(path, targetRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { }
        return false;
    }

    private static void DeleteEmptySourceItem(string itemPath)
    {
        try
        {
            if (!Directory.Exists(itemPath)) return;
            DeleteEmptySourceDirectories(itemPath, false);
            if (!Directory.EnumerateFileSystemEntries(itemPath).Any()) Directory.Delete(itemPath);
        }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex)) { }
    }

    private static void DeleteEmptySourceDirectories(string source, bool containsMetadata)
    {
        bool Delete(string directory, bool root)
        {
            bool empty = true;
            foreach (string child in Directory.EnumerateDirectories(directory))
            {
                if (root && containsMetadata && string.Equals(Path.GetFileName(child), WorkspacePaths.MetadataFolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!Delete(child, false)) empty = false;
            }
            if (Directory.EnumerateFiles(directory).Any()) empty = false;
            if (!empty || root) return false;
            try { Directory.Delete(directory); return true; }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex)) { return false; }
        }
        try { if (Directory.Exists(source)) Delete(source, true); }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex)) { }
    }

    private static void DeleteDirectoryIfExists(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        Directory.Delete(directory, recursive: true);
    }

    private static void MovePath(string source, string destination)
    {
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    private static void EnsureParent(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
    }

    private void ThrowFault(string phase, string path)
    {
        if (FaultInjector?.Invoke(phase, path) is { } exception) throw exception;
    }

    private static IReadOnlyList<string> CollectLockedFromException(Exception ex, PlanBuild build)
    {
        if (ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33)
            return build.Operations.Where(op => !op.IsDirectory).Select(op => op.SourceRelative).ToArray();
        return [];
    }

    private static WorkspaceTransferPlan EmptyPlan(WorkspaceTransferRequest request, string error) =>
        new(request.SourceRoot, request.TargetRoot, request.Mode, [], 0, 0, false, [], error);

    private static WorkspaceTransferResult Failed(int moved, int skipped, string error) =>
        new(WorkspaceTransferOutcome.Failed, moved, skipped, [], [], error);

    private sealed record SourceItem(string FullPath, string RelativePath, bool IsDirectory, long Length);
    private sealed record SourceWalk(IReadOnlyList<SourceItem> Files, IReadOnlyList<SourceItem> All, long TotalBytes, string? Error);
    private sealed record PlannedOperation(string SourceRelative, string TargetRelative, bool IsDirectory, bool OverwriteTarget);
    private sealed record PlanBuild(IReadOnlyList<PlannedOperation> Operations, int FileCount, int Skipped, long TotalBytes, string? Error);

    internal sealed class WorkspaceJournal
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; } = "";
        public string SourceRoot { get; set; } = "";
        public string TargetRoot { get; set; } = "";
        public string? StagingDirectory { get; set; }
        public string? RollbackDirectory { get; set; }
        public string? UndoDirectory { get; set; }
        public string? ConfigPath { get; set; }
        public WorkspaceTransferMode Mode { get; set; }
        public bool Committed { get; set; }
        public List<JournalOperation> Operations { get; set; } = [];
    }

    internal sealed class JournalOperation
    {
        public string Kind { get; set; } = "";
        public string? SourcePath { get; set; }
        public string? TargetPath { get; set; }
        public string? BackupPath { get; set; }
        public string? UndoPath { get; set; }
    }
}

