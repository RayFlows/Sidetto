// 文件职责：先核对迁移记录的身份、目录和每项操作，再恢复未完成的迁移。异常记录只报告，不碰文件。
using System.Security.Cryptography;
using System.Text.Json;

namespace Sidetto.App;

internal sealed partial class WorkspaceTransferEngine
{
    /// <summary>已提交和未提交共用校验；只按核实过的根和编号计算清理范围。</summary>
    internal void RecoverPending(Action<string>? log = null)
    {
        if (JournalRoot is not { } root || !Directory.Exists(root) || !SafeLocalPath(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*.json"))
        {
            try
            {
                var journal = SafeLocalPath(file) ? JsonSerializer.Deserialize<WorkspaceJournal>(File.ReadAllText(file)) : null;
                if (journal == null || !ValidateJournalPaths(journal, file))
                {
                    log?.Invoke(string.Format(UiText.WorkspaceRecoveryInvalid, file));
                    continue;
                }
                bool committed = journal.Committed || ConfigPointsTo(journal.ConfigPath, journal.TargetRoot);
                var residue = new List<string>();
                if (!committed && !Rollback(journal, file, residue))
                {
                    log?.Invoke(string.Format(UiText.WorkspaceRollbackFailed, journal.TargetRoot, string.Join("\n", residue)));
                    continue;
                }
                // 不对日志里的父路径执行递归删除。目录有陌生内容时保留日志和现场。
                if (!ValidateJournalPaths(journal, file) || committed && !CommittedCopiesIntact(journal))
                {
                    log?.Invoke(string.Format(UiText.WorkspaceRecoveryInvalid, file));
                    continue;
                }
                string txn = Path.Combine(journal.TargetRoot, WorkspacePaths.TransactionPrefix + journal.Id);
                DeleteDirectoryIfExists(Path.Combine(txn, "staged"));
                DeleteDirectoryIfExists(Path.Combine(txn, "rollback"));
                if (journal.UndoDirectory != null)
                    DeleteDirectoryIfExists(Path.Combine(journal.SourceRoot, WorkspacePaths.UndoPrefix + journal.Id));
                if (Directory.Exists(txn)) Directory.Delete(txn);
                File.Delete(file);
                log?.Invoke(string.Format(committed ? UiText.WorkspaceRecoveryCleaned : UiText.WorkspaceRecoveryRolledBack,
                    journal.TargetRoot));
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex) || ex is JsonException)
            { log?.Invoke(string.Format(UiText.WorkspaceRecoveryFailed, file, ex.Message)); }
        }
    }

    /// <summary>拒绝设备路径、路径别名和任何一级重解析点，避免规范化后看似位于项目内。</summary>
    private bool SafeLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !WorkspacePaths.IsSupportedLocalPath(path) ||
            path != WorkspacePaths.Normalize(path) || path.AsSpan(2).Contains(':')) return false;
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if (part.EndsWith('.') || part.EndsWith(' ') || _platform.IsReparsePoint(part)) return false;
        return true;
    }

    /// <summary>源、目标必须都是本次复制时的内容；仅仅又有一个同名源文件并不能证明原件还在。</summary>
    private static bool StillOurCopy(JournalOperation op)
    {
        return MatchesCopy(op.SourcePath, op.Fingerprint) && MatchesCopy(op.TargetPath, op.Fingerprint);
    }

    /// <summary>没有记录摘要的旧事务保留现场，避免只根据文件名移除唯一副本。</summary>
    private static bool MatchesCopy(string? path, string? fingerprint)
    {
        if (fingerprint is not { Length: 64 } || !File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)) == fingerprint;
    }

    /// <summary>突然退出后，先确认替换结果还在，跨卷移动也要确认撤销区里的原件仍有对应副本。</summary>
    private static bool CommittedCopiesIntact(WorkspaceJournal journal)
    {
        var copies = journal.Operations.Where(op => op.Kind == "target-file-committed" && op.SourcePath != null)
            .ToLookup(op => op.SourcePath, StringComparer.OrdinalIgnoreCase);
        foreach (var op in journal.Operations)
        {
            if (op.Kind == "target-backed-up" && Path.Exists(op.BackupPath) && !Path.Exists(op.TargetPath)) return false;
            if (op.Kind == "source-moved-undo" && Path.Exists(op.UndoPath) &&
                !copies[op.SourcePath].Any(copy => MatchesCopy(op.UndoPath, copy.Fingerprint) &&
                    MatchesCopy(copy.TargetPath, copy.Fingerprint))) return false;
        }
        return true;
    }

    /// <summary>编号和日志文件名、两侧工作目录、备份与原相对路径必须一一对应。</summary>
    private bool ValidateJournalPaths(WorkspaceJournal j, string file)
    {
        if (j.Version != 1 || !Guid.TryParseExact(j.Id, "N", out _) || Path.GetFileName(file) != j.Id + ".json" ||
            !Enum.IsDefined(j.Mode) || j.Operations == null || !SafeLocalPath(j.SourceRoot) || !SafeLocalPath(j.TargetRoot) ||
            !Directory.Exists(j.TargetRoot) || !Directory.Exists(j.SourceRoot) || OverlapsPersonalJournal(j.TargetRoot) ||
            WorkspacePaths.IsSameOrInside(j.TargetRoot, j.SourceRoot)) return false;
        var txn = Path.Combine(j.TargetRoot, WorkspacePaths.TransactionPrefix + j.Id);
        var undo = Path.Combine(j.SourceRoot, WorkspacePaths.UndoPrefix + j.Id);
        if (!Directory.Exists(txn) || j.RollbackDirectory != Path.Combine(txn, "rollback") || !SafeLocalPath(j.RollbackDirectory) ||
            j.StagingDirectory != null && (j.StagingDirectory != Path.Combine(txn, "staged") || !SafeLocalPath(j.StagingDirectory)) ||
            j.UndoDirectory != null && (j.UndoDirectory != undo || !SafeLocalPath(undo) || j.Mode != WorkspaceTransferMode.Move) ||
            (j.StagingDirectory != null) != (j.Mode == WorkspaceTransferMode.Copy || j.UndoDirectory != null) ||
            j.ConfigPath != null && (PublicRoot == null || !SafeLocalPath(j.ConfigPath) ||
                                     !WorkspacePaths.EqualsPath(j.ConfigPath, WorkspacePaths.ConfigPath(PublicRoot)))) return false;
        if (PublicRoot is { } root && (WorkspacePaths.IsWithinMetadata(j.SourceRoot, root) ||
            WorkspacePaths.IsWithinMetadata(j.TargetRoot, root))) return false;

        bool ProjectPath(string? path, string parent) => SafeLocalPath(path) &&
            !OverlapsPersonalJournal(path!) && !WorkspacePaths.EqualsPath(path!, parent) && WorkspacePaths.IsSameOrInside(parent, path!) &&
            !WorkspacePaths.IsReservedName(Path.GetRelativePath(parent, path!).Split(Path.DirectorySeparatorChar)[0]) &&
            (PublicRoot == null || !WorkspacePaths.IsWithinMetadata(path!, PublicRoot));
        bool Source(string? path) => ProjectPath(path, j.SourceRoot) && !WorkspacePaths.IsSameOrInside(j.TargetRoot, path!);
        bool Target(string? path) => ProjectPath(path, j.TargetRoot);
        foreach (var op in j.Operations)
        {
            if (op == null) return false;
            bool valid = op.Kind switch
            {
                "dir-created" => Target(op.TargetPath),
                "target-file-committed" => j.StagingDirectory != null && Target(op.TargetPath) &&
                    (op.SourcePath == null || Source(op.SourcePath)),
                "source-moved-target" => j.Mode == WorkspaceTransferMode.Move && j.StagingDirectory == null &&
                    Source(op.SourcePath) && Target(op.TargetPath),
                "source-moved-undo" => j.UndoDirectory != null && Source(op.SourcePath) && SafeLocalPath(op.UndoPath) &&
                    op.UndoPath == Path.Combine(undo, Path.GetRelativePath(j.SourceRoot, op.SourcePath!)),
                "target-backed-up" => Target(op.TargetPath) && SafeLocalPath(op.BackupPath) &&
                    op.BackupPath == Path.Combine(j.RollbackDirectory, Path.GetRelativePath(j.TargetRoot, op.TargetPath!)),
                _ => false
            };
            if (!valid) return false;
        }
        return KnownTransactionContents(j, txn);
    }

    /// <summary>当次提交与下次恢复共用清理边界。</summary>
    private bool KnownTransactionContents(WorkspaceJournal j, string txn)
    {
        if (!SafeLocalPath(txn) || !SafeLocalPath(j.RollbackDirectory) ||
            j.StagingDirectory != null && !SafeLocalPath(j.StagingDirectory) ||
            j.UndoDirectory != null && !SafeLocalPath(j.UndoDirectory)) return false;
        if (Directory.Exists(txn) && Directory.EnumerateFileSystemEntries(txn).Any(path =>
                path != j.StagingDirectory && path != j.RollbackDirectory)) return false;
        // 中断时来不及记下的备份可能是唯一一份原件。未知的备份、撤销文件及链接一律留下。
        var backups = j.Operations.Where(op => op.Kind == "target-backed-up").Select(op => op.BackupPath!).ToHashSet();
        var originals = j.Operations.Where(op => op.Kind == "source-moved-undo").Select(op => op.UndoPath!).ToHashSet();
        if (!StagingMatchesSource(j.StagingDirectory, j.SourceRoot) || !KnownTree(j.RollbackDirectory, backups) ||
            !KnownTree(j.UndoDirectory, originals)) return false;
        // 已打开文件的程序仍可能在原件改名后继续写入。收尾和下次启动时都要保留这份新内容。
        foreach (var op in j.Operations)
        {
            if (op.Kind == "target-backed-up" && op.BackupSnapshot != null && op.BackupPath is { } backup &&
                Path.Exists(backup) && op.BackupSnapshot != WorkspaceConflict.SnapshotAt(backup, _platform, CancellationToken.None))
                return false;
        }
        return true;
    }

    /// <summary>未提交的暂存文件没有逐项日志。只有在原目录中仍能找到完全相同的文件，才可以清理。</summary>
    private bool StagingMatchesSource(string? staged, string source)
    {
        if (staged == null || !Directory.Exists(staged)) return true;
        foreach (string path in Directory.EnumerateFileSystemEntries(staged))
        {
            string original = Path.Combine(source, Path.GetFileName(path));
            if (!SafeLocalPath(path) || !SafeLocalPath(original)) return false;
            if (Directory.Exists(path))
            {
                if (!Directory.Exists(original) || !StagingMatchesSource(path, original)) return false;
                continue;
            }
            if (!File.Exists(original)) return false;
            using var copy = File.OpenRead(path);
            if (!MatchesCopy(original, Convert.ToHexString(SHA256.HashData(copy)))) return false;
        }
        return true;
    }

    /// <summary>备份和撤销目录中不允许出现记录之外的文件或重解析点。</summary>
    private bool KnownTree(string? directory, HashSet<string>? known)
    {
        if (directory == null || !Directory.Exists(directory)) return true;
        foreach (string item in Directory.EnumerateFileSystemEntries(directory))
        {
            if (_platform.IsReparsePoint(item)) return false;
            bool owned = known == null || known.Contains(item);
            if (Directory.Exists(item))
            {
                if (!KnownTree(item, owned ? null : known)) return false;
            }
            else if (!owned) return false;
        }
        return true;
    }
}
