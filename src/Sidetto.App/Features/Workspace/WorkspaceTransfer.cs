// 文件职责：按规划执行同卷移动或分阶段复制，记录事务、验证副本并在失败时回滚。
using System.Security.Cryptography;
using System.Text.Json;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal enum WorkspaceTransferMode { Move, Copy }
internal enum WorkspaceConflictChoice { Skip, Overwrite, Rename, Cancel }
internal enum WorkspaceTransferOutcome { Succeeded, Canceled, Failed, RolledBack, RollbackFailed }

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
    string? SourceItemPath = null,
    IReadOnlySet<WorkspaceConflict>? ApprovedOverwrites = null);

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
    string? Error,
    string? CleanupWarning = null,
    int CreatedDirectories = 0);

internal sealed partial class WorkspaceTransferEngine
{
    private readonly IWorkspacePlatform _platform;
    private readonly IWorkspaceLockInspector _locks;
    private readonly Action<string, LogLevel> _log;
    private readonly string? _journalRoot;
    private readonly string? _personalJournalRoot;
    private readonly string? _publicRoot;
    private readonly Func<string?>? _journalRootProvider;
    private readonly Func<string?>? _publicRootProvider;

    internal WorkspaceTransferEngine(IWorkspacePlatform platform, IWorkspaceLockInspector locks,
        Action<string, LogLevel> log, string? journalRoot = null, string? publicRoot = null,
        Func<string?>? journalRootProvider = null, Func<string?>? publicRootProvider = null, string? personalJournalRoot = null)
    {
        _platform = platform;
        _locks = locks;
        _log = log;
        _journalRoot = journalRoot;
        _personalJournalRoot = personalJournalRoot;
        _publicRoot = publicRoot;
        _journalRootProvider = journalRootProvider;
        _publicRootProvider = publicRootProvider;
    }

    /// <summary>测试注入点：phase 为 copy/commit/undo/config/cleanup/rollback 等阶段名。</summary>
    internal Func<string, string, Exception?>? FaultInjector { get; set; }

    internal string? PublicRoot => _publicRoot ?? _publicRootProvider?.Invoke();
    // 普通权限无法写入公共配置区。按运行权限分别保存和恢复，管理员进程绝不执行个人目录里的恢复记录。
    private string? JournalRoot => _personalJournalRoot != null && !_platform.IsAdministrator
        ? _personalJournalRoot : _journalRoot ?? _journalRootProvider?.Invoke();

    /// <summary>在调用方持有的工作区写锁下执行一个来源的事务，提交后保留任何清理警告。</summary>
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
            // 无法持久化可供重启恢复的记录时，不开始移动文件。
            PersistJournal(journalPath, journal);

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
                // 从复制到移动原件之间，编辑器可能已保存了新版本。此时两份都要保留。
                if (undoDirectory != null && !CommittedCopiesIntact(journal))
                    throw new IOException(string.Format(UiText.WorkspaceVerifyFailed, target));
                request.CommitConfig?.Invoke();
                journal.Committed = true;
                string? warning = null;
                try { PersistJournal(journalPath, journal); }
                catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
                {
                    _log(string.Format(UiText.WorkspaceCleanupWarning, target, ex.Message), LogLevel.Warning);
                }
                try
                {
                    ThrowFault("cleanup", transactionDirectory);
                    // 配置已提交，不能再回滚；原件或目录内容在提交期间变化时，保留日志和撤销区。
                    if (!KnownTransactionContents(journal, transactionDirectory) ||
                        !CommittedCopiesIntact(journal))
                        throw new IOException(string.Format(UiText.WorkspaceVerifyFailed, undoDirectory ?? transactionDirectory));
                    if (undoDirectory != null) DeleteDirectoryIfExists(undoDirectory);
                    DeleteDirectoryIfExists(transactionDirectory);
                    if (request.Mode == WorkspaceTransferMode.Move)
                        DeleteMovedDirectories(source, build.Operations);
                    DeleteJournal(journalPath);
                }
                catch (Exception ex) when (ex is OperationCanceledException || WorkspaceConfigStore.IsRecoverable(ex))
                {
                    warning = string.Format(UiText.WorkspaceCleanupPending,
                        undoDirectory == null ? transactionDirectory : transactionDirectory + "\n" + undoDirectory, ex.Message);
                    _log(warning, LogLevel.Warning);
                }
                return new(WorkspaceTransferOutcome.Succeeded, build.FileCount, build.Skipped, [], [], null,
                    warning, journal.Operations.Count(op => op.Kind == "dir-created"));
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException
                or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception
                or ArgumentException or NotSupportedException or PathTooLongException)
            {
                var residue = new List<string>();
                bool rollbackFailed = !Rollback(journal, journalPath, residue, cancellationToken: CancellationToken.None);
                if (!rollbackFailed && !KnownTransactionContents(journal, transactionDirectory))
                {
                    residue.Add(transactionDirectory);
                    if (undoDirectory != null) residue.Add(undoDirectory);
                    rollbackFailed = true;
                }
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
        var fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string phase = request.Mode == WorkspaceTransferMode.Copy ? UiText.WorkspacePhaseCopying : UiText.WorkspacePhaseCopyingMove;
        foreach (var op in files)
        {
            ct.ThrowIfCancellationRequested();
            ThrowFault("copy", op.SourceRelative);
            string sourcePath = Path.Combine(source, op.SourceRelative);
            string stagedPath = Path.Combine(stagingDirectory, op.SourceRelative);
            EnsureParent(stagedPath);
            fingerprints[op.SourceRelative] = CopyAndVerify(sourcePath, stagedPath, ct, chunk =>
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
                Kind = "target-file-committed", TargetPath = targetPath, SourcePath = Path.Combine(source, op.SourceRelative),
                Fingerprint = fingerprints[op.SourceRelative],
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
        // 清点到写入之间，项目里的子目录也可能被替换为链接。合并目录和新增文件同样需要复核。
        if (!SafeLocalPath(targetPath))
            throw new IOException(string.Format(UiText.WorkspaceReparsePoint, targetPath));
        if (op.Overwrite is not { } overwrite) return;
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
            BackupSnapshot = overwrite.Snapshot,
        });
        // 移到撤销区后复核实际拿到的文件。若写入期间被替换，沿正常回滚路径还原，不能清理这份备份。
        if (overwrite.Snapshot != WorkspaceConflict.SnapshotAt(backupPath, _platform, CancellationToken.None))
            throw new IOException(UiText.WorkspaceConflictChanged);
    }

    private static string CopyAndVerify(string sourcePath, string destinationPath, CancellationToken ct, Action<long> progressed)
    {
        string sourceHash, destinationHash;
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
        return destinationHash;
    }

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
                        if (op.TargetPath != null && File.Exists(op.TargetPath))
                        {
                            // 再次恢复时不能删掉用户已替换的文件，或把上次恢复的旧版本当作新副本。
                            if (!StillOurCopy(op)) { residue.Add(op.TargetPath); ok = false; }
                            else File.Delete(op.TargetPath);
                        }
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

    /// <summary>只清理此次确实迁移过的空目录。不能遍历并删除用户选择跳过的目录或操作中途出现的新目录。</summary>
    private void DeleteMovedDirectories(string source, IReadOnlyList<PlannedOperation> operations)
    {
        foreach (var op in operations.Reverse())
        {
            if (!op.IsDirectory) continue;
            string path = Path.Combine(source, op.SourceRelative);
            try
            {
                if (SafeLocalPath(path) && Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path);
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex)) { }
        }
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

    private static WorkspaceTransferResult Failed(int moved, int skipped, string error) =>
        new(WorkspaceTransferOutcome.Failed, moved, skipped, [], [], error);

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
        public string? BackupSnapshot { get; set; }
        public string? UndoPath { get; set; }
        public string? Fingerprint { get; set; }
    }
}
