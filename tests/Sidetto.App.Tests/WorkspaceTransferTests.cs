// 文件职责：测试迁移事务、冲突策略、同/跨卷回滚、占用、拖入和日志恢复。
using System.Text.Json;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App.Tests;

[TestClass]
public sealed partial class WorkspaceTransferTests
{
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; }
        internal string Source { get; }
        internal string Target { get; }
        internal string PublicRoot { get; }
        internal string JournalRoot { get; }
        internal FakeWorkspacePlatform Platform { get; }
        internal FakeWorkspaceSecurity Security { get; } = new();
        internal FakeWorkspaceLockInspector Locks { get; } = new();
        internal List<string> Logs { get; } = [];
        internal WorkspaceTransferEngine Engine { get; }

        internal Fixture(bool crossVolume = false)
        {
            Root = Path.Combine(Path.GetTempPath(), "Sidetto.TransferTests", Guid.NewGuid().ToString("N"));
            Source = Path.Combine(Root, "Source");
            Target = Path.Combine(Root, "Target");
            PublicRoot = Path.Combine(Root, "Public");
            JournalRoot = Path.Combine(Root, "Journal");
            Directory.CreateDirectory(Source);
            Directory.CreateDirectory(Target);
            Directory.CreateDirectory(PublicRoot);
            Directory.CreateDirectory(JournalRoot);
            Platform = new FakeWorkspacePlatform
            {
                PublicFolder = PublicRoot,
                VolumeResolver = path => crossVolume &&
                    WorkspacePaths.IsSameOrInside(Target, WorkspacePaths.Normalize(path)) ? "V2" : "V1",
            };
            Engine = new WorkspaceTransferEngine(Platform, Locks, (message, _) => Logs.Add(message), JournalRoot, PublicRoot);
        }

        internal void Write(string root, string relative, string content)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        internal static string Read(string root, string relative) => File.ReadAllText(Path.Combine(root, relative));
        internal static bool Exists(string root, string relative) => File.Exists(Path.Combine(root, relative));
        internal static bool DirExists(string root, string relative) => Directory.Exists(Path.Combine(root, relative));

        /// <summary>与界面一样，覆盖只同意当次预检看见的冲突。</summary>
        internal WorkspaceTransferResult Move(WorkspaceConflictChoice choice, Action? commit = null,
            bool sourceContainsMetadata = false, bool targetIsPublic = false,
            IProgress<WorkspaceProgress>? progress = null, CancellationToken ct = default)
        {
            var request = new WorkspaceTransferRequest(Source, Target, WorkspaceTransferMode.Move, choice,
                SourceContainsMetadata: sourceContainsMetadata, TargetIsPublicRoot: targetIsPublic, CommitConfig: commit);
            if (choice == WorkspaceConflictChoice.Overwrite)
                request = request with { ApprovedOverwrites = Engine.PlanCore(request, ct).Conflicts.ToHashSet() };
            return Engine.ExecuteCore(request, progress, ct);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class SyncProgress(Action<WorkspaceProgress> action) : IProgress<WorkspaceProgress>
    {
        public void Report(WorkspaceProgress value) => action(value);
    }

    [TestMethod]
    public void MoveWithoutKeepMovesFilesAndPreservesPublicMetadata()
    {
        using var f = new Fixture();
        f.Write(f.Source, "a.txt", "A");
        f.Write(f.Source, "Sub/b.txt", "B");
        f.Write(f.Source, ".sidetto/workspace.json", "{}");
        bool committed = false;
        var result = f.Move(WorkspaceConflictChoice.Skip, () => committed = true, sourceContainsMetadata: true);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual(2, result.MovedOrCopied);
        Assert.IsTrue(committed);
        Assert.AreEqual("A", Fixture.Read(f.Target, "a.txt"));
        Assert.AreEqual("B", Fixture.Read(f.Target, "Sub/b.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, ".sidetto/workspace.json"));
        Assert.IsTrue(Directory.Exists(f.Source));
        Assert.IsTrue(Fixture.Exists(f.Source, ".sidetto/workspace.json"));
        Assert.IsFalse(Directory.Exists(Path.Combine(f.Source, "Sub")));
        Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(f.JournalRoot).Count());
    }

    [TestMethod]
    public void CopyModeKeepsSourceAndEmptyDirectories()
    {
        using var f = new Fixture();
        f.Write(f.Source, "a.txt", "A");
        Directory.CreateDirectory(Path.Combine(f.Source, "Empty"));
        var result = f.Engine.ExecuteCore(new WorkspaceTransferRequest(f.Source, f.Target, WorkspaceTransferMode.Copy,
            WorkspaceConflictChoice.Skip), null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("A", Fixture.Read(f.Target, "a.txt"));
        Assert.IsTrue(Fixture.DirExists(f.Target, "Empty"));
        Assert.AreEqual("A", Fixture.Read(f.Source, "a.txt"));
        Assert.IsTrue(Fixture.DirExists(f.Source, "Empty"));
    }

    [TestMethod]
    public void ConflictSkipKeepsSourceAndTarget()
    {
        using var f = new Fixture();
        f.Write(f.Source, "a.txt", "src");
        f.Write(f.Target, "a.txt", "dst");
        var result = f.Move(WorkspaceConflictChoice.Skip);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual(0, result.MovedOrCopied);
        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual("src", Fixture.Read(f.Source, "a.txt"));
        Assert.AreEqual("dst", Fixture.Read(f.Target, "a.txt"));
    }

    [TestMethod]
    public void ConflictOverwriteReplacesTargetAndRollsBackOnConfigFailure()
    {
        using (var f = new Fixture())
        {
            f.Write(f.Source, "a.txt", "src");
            f.Write(f.Target, "a.txt", "dst");
            var result = f.Move(WorkspaceConflictChoice.Overwrite);
            Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
            Assert.AreEqual("src", Fixture.Read(f.Target, "a.txt"));
            Assert.IsFalse(Fixture.Exists(f.Source, "a.txt"));
        }
        using (var f = new Fixture())
        {
            f.Write(f.Source, "a.txt", "src");
            f.Write(f.Target, "a.txt", "dst");
            var result = f.Move(WorkspaceConflictChoice.Overwrite, () => throw new IOException("config failed"));
            Assert.AreEqual(WorkspaceTransferOutcome.RolledBack, result.Outcome, result.Error);
            Assert.AreEqual("src", Fixture.Read(f.Source, "a.txt"));
            Assert.AreEqual("dst", Fixture.Read(f.Target, "a.txt"));
            Assert.IsFalse(Fixture.Exists(f.Target, "a (1).txt"));
            Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(f.JournalRoot).Count());
        }
    }

    [TestMethod]
    public void ConflictRenameCreatesUniqueName()
    {
        using var f = new Fixture();
        f.Write(f.Source, "a.txt", "src");
        f.Write(f.Target, "a.txt", "dst");
        f.Write(f.Target, "a (1).txt", "dst1");
        var result = f.Move(WorkspaceConflictChoice.Rename);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("dst", Fixture.Read(f.Target, "a.txt"));
        Assert.AreEqual("src", Fixture.Read(f.Target, "a (2).txt"));
        Assert.IsFalse(Fixture.Exists(f.Source, "a.txt"));
    }

    [TestMethod]
    public void DirectoryMergeAndNestedConflictAreHandled()
    {
        using var f = new Fixture();
        f.Write(f.Source, "d/same.txt", "src");
        f.Write(f.Source, "d/new.txt", "new");
        f.Write(f.Target, "d/same.txt", "dst");
        var result = f.Move(WorkspaceConflictChoice.Skip);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("dst", Fixture.Read(f.Target, "d/same.txt"));
        Assert.AreEqual("new", Fixture.Read(f.Target, "d/new.txt"));
        Assert.AreEqual("src", Fixture.Read(f.Source, "d/same.txt"));
        Assert.IsFalse(Fixture.Exists(f.Source, "d/new.txt"));
    }

    [TestMethod]
    public void FileOverwritingDirectoryRollsBackAndSucceeds()
    {
        using (var f = new Fixture())
        {
            f.Write(f.Source, "x", "src-file");
            f.Write(f.Target, "x/keep.txt", "dst-dir");
            var result = f.Move(WorkspaceConflictChoice.Overwrite, () => throw new IOException("fail config"));
            Assert.AreEqual(WorkspaceTransferOutcome.RolledBack, result.Outcome, result.Error);
            Assert.AreEqual("src-file", Fixture.Read(f.Source, "x"));
            Assert.IsTrue(Fixture.DirExists(f.Target, "x"));
            Assert.AreEqual("dst-dir", Fixture.Read(f.Target, "x/keep.txt"));
        }
        using (var f = new Fixture())
        {
            f.Write(f.Source, "x", "src-file");
            f.Write(f.Target, "x/keep.txt", "dst-dir");
            var result = f.Move(WorkspaceConflictChoice.Overwrite);
            Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
            Assert.AreEqual("src-file", Fixture.Read(f.Target, "x"));
            Assert.IsFalse(Fixture.DirExists(f.Target, "x/keep.txt"));
        }
    }

    [TestMethod]
    public void DirectoryOverwritingFileRollsBackAndSucceeds()
    {
        using (var f = new Fixture())
        {
            f.Write(f.Source, "d/f.txt", "src");
            f.Write(f.Target, "d", "dst-file");
            var result = f.Move(WorkspaceConflictChoice.Overwrite, () => throw new IOException("fail config"));
            Assert.AreEqual(WorkspaceTransferOutcome.RolledBack, result.Outcome, result.Error);
            Assert.AreEqual("src", Fixture.Read(f.Source, "d/f.txt"));
            Assert.AreEqual("dst-file", Fixture.Read(f.Target, "d"));
        }
        using (var f = new Fixture())
        {
            f.Write(f.Source, "d/f.txt", "src");
            f.Write(f.Target, "d", "dst-file");
            var result = f.Move(WorkspaceConflictChoice.Overwrite);
            Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
            Assert.AreEqual("src", Fixture.Read(f.Target, "d/f.txt"));
            Assert.IsTrue(Fixture.DirExists(f.Target, "d"));
        }
    }

    [TestMethod]
    public void SameVolumeFaultAndCancellationRollBack()
    {
        using (var f = new Fixture())
        {
            f.Write(f.Source, "one.txt", "1");
            f.Write(f.Source, "two.txt", "2");
            int faults = 0;
            f.Engine.FaultInjector = (phase, path) =>
                phase == "commit" && path.EndsWith("two.txt", StringComparison.Ordinal) && Interlocked.Increment(ref faults) == 1
                    ? new IOException("injected commit failure") : null;
            var result = f.Move(WorkspaceConflictChoice.Skip);
            Assert.AreEqual(WorkspaceTransferOutcome.RolledBack, result.Outcome, result.Error);
            Assert.AreEqual("1", Fixture.Read(f.Source, "one.txt"));
            Assert.AreEqual("2", Fixture.Read(f.Source, "two.txt"));
            Assert.IsFalse(Fixture.Exists(f.Target, "one.txt"));
            Assert.IsFalse(Fixture.Exists(f.Target, "two.txt"));
        }
        using (var f = new Fixture())
        {
            f.Write(f.Source, "one.txt", "1");
            f.Write(f.Source, "two.txt", "2");
            using var cts = new CancellationTokenSource();
            var progress = new SyncProgress(progress => { if (progress.Completed >= 1) cts.Cancel(); });
            var result = f.Move(WorkspaceConflictChoice.Skip, progress: progress, ct: cts.Token);
            Assert.AreEqual(WorkspaceTransferOutcome.Canceled, result.Outcome, result.Error);
            Assert.AreEqual("1", Fixture.Read(f.Source, "one.txt"));
            Assert.AreEqual("2", Fixture.Read(f.Source, "two.txt"));
            Assert.IsFalse(Fixture.Exists(f.Target, "one.txt"));
        }
    }

    [TestMethod]
    public void CrossVolumeMoveCopiesVerifiesAndCleansSource()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "a.txt", "A");
        f.Write(f.Source, "Sub/b.txt", "B");
        Directory.CreateDirectory(Path.Combine(f.Source, "Empty"));
        var result = f.Move(WorkspaceConflictChoice.Skip);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual(2, result.MovedOrCopied);
        Assert.AreEqual("A", Fixture.Read(f.Target, "a.txt"));
        Assert.AreEqual("B", Fixture.Read(f.Target, "Sub/b.txt"));
        Assert.IsFalse(Fixture.Exists(f.Source, "a.txt"));
        Assert.IsFalse(Fixture.Exists(f.Source, "Sub/b.txt"));
        Assert.IsFalse(Directory.Exists(Path.Combine(f.Source, "Sub")));
        Assert.IsFalse(Directory.Exists(Path.Combine(f.Source, "Empty")));
        Assert.AreEqual(0, Directory.EnumerateDirectories(f.Source).Count());
        Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(f.JournalRoot).Count());
    }

    [TestMethod]
    public void CrossVolumeCopyKeepsSource()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "a.txt", "A");
        Directory.CreateDirectory(Path.Combine(f.Source, "Empty"));
        var result = f.Engine.ExecuteCore(new WorkspaceTransferRequest(f.Source, f.Target, WorkspaceTransferMode.Copy,
            WorkspaceConflictChoice.Skip), null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("A", Fixture.Read(f.Target, "a.txt"));
        Assert.IsTrue(Fixture.DirExists(f.Target, "Empty"));
        Assert.AreEqual("A", Fixture.Read(f.Source, "a.txt"));
        Assert.IsTrue(Fixture.DirExists(f.Source, "Empty"));
    }

    [STATestMethod]
    [DataRow("after-copy")]
    [DataRow("commit")]
    [DataRow("undo")]
    [DataRow("before-config")]
    public void CrossVolumeFailuresRollBackSourceAndTarget(string phase)
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "a.txt", "src");
        f.Write(f.Source, "b.txt", "B");
        f.Write(f.Target, "a.txt", "dst");
        int faults = 0;
        f.Engine.FaultInjector = (current, _) =>
            current == phase && Interlocked.Increment(ref faults) == 1 ? new IOException("injected " + phase) : null;
        var result = f.Move(WorkspaceConflictChoice.Overwrite);
        Assert.IsTrue(result.Outcome is WorkspaceTransferOutcome.RolledBack or WorkspaceTransferOutcome.Canceled, result.Outcome + ": " + result.Error);
        Assert.AreEqual("src", Fixture.Read(f.Source, "a.txt"));
        Assert.AreEqual("B", Fixture.Read(f.Source, "b.txt"));
        Assert.AreEqual("dst", Fixture.Read(f.Target, "a.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "b.txt"));
        Assert.AreEqual(0, Directory.EnumerateDirectories(f.Target, ".sidetto-txn-*").Count());
        Assert.AreEqual(0, Directory.EnumerateDirectories(f.Source, ".sidetto-undo-*").Count());
        Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(f.JournalRoot).Count());
    }

    [TestMethod]
    public void LockedFilesBlockDropBeforeMutation()
    {
        using var f = new Fixture();
        f.Write(f.Source, "locked.txt", "L");
        f.Locks.Handler = files => [new WorkspaceLockedFileInfo(files[0], ["notepad (PID 42)"])];
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        string sourceFile = Path.Combine(f.Source, "locked.txt");
        var selection = drop.Prepare([sourceFile], f.Target);
        var plan = drop.Plan(selection, f.Target, false, WorkspaceTransferMode.Move);
        Assert.AreEqual(1, plan.LockedFiles.Count);
        var result = drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip, null).GetAwaiter().GetResult();
        Assert.AreEqual(WorkspaceTransferOutcome.Failed, result.Outcome);
        Assert.AreEqual(1, result.LockedFiles.Count);
        Assert.AreEqual("L", Fixture.Read(f.Source, "locked.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "locked.txt"));
    }

    [TestMethod]
    public void ActualOpenFileCausesRollback()
    {
        using var f = new Fixture();
        f.Write(f.Source, "a.txt", "A");
        f.Write(f.Source, "b.txt", "B");
        using var handle = new FileStream(Path.Combine(f.Source, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = f.Move(WorkspaceConflictChoice.Skip);
        Assert.IsTrue(result.Outcome is WorkspaceTransferOutcome.RolledBack or WorkspaceTransferOutcome.Failed, result.Outcome + ": " + result.Error);
        Assert.AreEqual("A", Fixture.Read(f.Source, "a.txt"));
        Assert.AreEqual("B", Fixture.Read(f.Source, "b.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "a.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "b.txt"));
    }

    /// <summary>单件能放下但整批超出空间或磁盘已满时，第一项也不能先移走。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(6)]
    public async Task DropChecksSpaceForAllCrossVolumeItemsBeforeMoving(int free)
    {
        using var f = new Fixture(crossVolume: true);
        f.Platform.FreeSpace = free;
        f.Write(f.Source, "one", "1234");
        f.Write(f.Source, "two", "5678");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selected = drop.Prepare([Path.Combine(f.Source, "one"), Path.Combine(f.Source, "two")], f.Target);
        var result = await drop.ExecuteAsync(selected, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip, null);
        Assert.AreEqual(WorkspaceTransferOutcome.Failed, result.Outcome);
        StringAssert.Contains(result.Error!, f.Target);
        Assert.AreEqual("1234", Fixture.Read(f.Source, "one"));
        Assert.AreEqual("5678", Fixture.Read(f.Source, "two"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.Target));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.JournalRoot));
    }

    /// <summary>同卷移动无需副本；同一批文件以复制方式导入时必须先为整批副本留够空间。</summary>
    [TestMethod]
    public async Task CopyChecksCombinedSpaceEvenWhenSourceAndDestinationShareAVolume()
    {
        using var f = new Fixture();
        f.Platform.FreeSpace = 6;
        f.Write(f.Source, "one", "1234");
        f.Write(f.Source, "two", "5678");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "one"), Path.Combine(f.Source, "two")], f.Target);
        Assert.IsNull(drop.Plan(selection, f.Target, false, WorkspaceTransferMode.Move).Error);
        var copy = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Copy, WorkspaceConflictChoice.Skip, null);
        Assert.AreEqual(WorkspaceTransferOutcome.Failed, copy.Outcome);
        StringAssert.Contains(copy.Error!, f.Target);
        Assert.AreEqual("1234", Fixture.Read(f.Source, "one"));
        Assert.AreEqual("5678", Fixture.Read(f.Source, "two"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.Target));
    }

    [TestMethod]
    public void ReparseAndDiskSpaceAreRejected()
    {
        using (var f = new Fixture())
        {
            f.Write(f.Source, "link/inside.txt", "X");
            f.Platform.Links.Add(WorkspacePaths.Normalize(Path.Combine(f.Source, "link")));
            var plan = f.Engine.PlanCore(new WorkspaceTransferRequest(f.Source, f.Target, WorkspaceTransferMode.Move,
                WorkspaceConflictChoice.Skip));
            Assert.IsNotNull(plan.Error);
            StringAssert.Contains(plan.Error, "link");
            Assert.IsFalse(Fixture.Exists(f.Target, "link/inside.txt"));
        }
        using (var f = new Fixture(crossVolume: true))
        {
            f.Write(f.Source, "big.bin", "0123456789");
            f.Platform.FreeSpace = 1;
            var plan = f.Engine.PlanCore(new WorkspaceTransferRequest(f.Source, f.Target, WorkspaceTransferMode.Move,
                WorkspaceConflictChoice.Skip));
            Assert.IsNotNull(plan.Error);
            StringAssert.Contains(plan.Error, f.Target);
        }
    }

    [TestMethod]
    public void DropRulesIgnoreInsideRejectContainingAndDeduplicate()
    {
        using var f = new Fixture();
        f.Write(f.Source, "folder/inner/a.txt", "A");
        f.Write(f.Source, "x.txt", "X");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var drive = drop.Prepare([Path.GetPathRoot(f.Source)!], f.Target);
        Assert.AreEqual(UiText.WorkspaceImportDriveError, drive.Error);
        var inside = drop.Prepare([Path.Combine(f.Target, "already.txt")], f.Target);
        Assert.IsTrue(inside.Ignored);
        var containing = drop.Prepare([f.Root], f.Target);
        Assert.IsNotNull(containing.Error);
        var nested = drop.Prepare(
            [Path.Combine(f.Source, "folder"), Path.Combine(f.Source, "folder", "inner", "a.txt"), Path.Combine(f.Source, "x.txt")],
            f.Target);
        Assert.IsNull(nested.Error);
        Assert.HasCount(2, nested.Paths);
        var fixedRoot = drop.Prepare([f.PublicRoot], f.Target, f.PublicRoot);
        Assert.IsNotNull(fixedRoot.Error);
        var publicAncestor = drop.Prepare([f.Root], f.Target, f.PublicRoot);
        Assert.IsNotNull(publicAncestor.Error);
    }

    /// <summary>现有的目标目录链接和预检后出现的链接都不能把新项目导向工作区之外。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ImportWillNotMergeIntoRedirectedSubdirectory(bool redirectAfterCopy)
    {
        using var f = new Fixture();
        f.Write(f.Source, "folder/sub/file.txt", "keep");
        string nested = Directory.CreateDirectory(Path.Combine(f.Target, "folder", "sub")).FullName;
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "folder")], f.Target);
        if (redirectAfterCopy)
            f.Engine.FaultInjector = (phase, _) =>
            {
                if (phase == "after-copy") f.Platform.Links.Add(nested);
                return null;
            };
        else f.Platform.Links.Add(nested);
        var result = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Copy,
            WorkspaceConflictChoice.Overwrite, null);
        Assert.AreNotEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome);
        Assert.AreEqual("keep", Fixture.Read(f.Source, "folder/sub/file.txt"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(nested));
    }

    [TestMethod]
    public void DropMovesFolderRecursivelyAndResolvesConflict()
    {
        using var f = new Fixture();
        f.Write(f.Source, "folder/a.txt", "src-a");
        f.Write(f.Source, "folder/b.txt", "B");
        f.Write(f.Target, "folder/a.txt", "dst-a");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "folder")], f.Target);
        var result = drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Rename, null).GetAwaiter().GetResult();
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("dst-a", Fixture.Read(f.Target, "folder/a.txt"));
        Assert.AreEqual("src-a", Fixture.Read(f.Target, "folder/a (1).txt"));
        Assert.AreEqual("B", Fixture.Read(f.Target, "folder/b.txt"));
        Assert.IsFalse(Fixture.DirExists(f.Source, "folder"));
    }

    [TestMethod]
    public void DropCrossVolumeFailureDoesNotLoseSource()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "drop.txt", "DROP");
        int faults = 0;
        f.Engine.FaultInjector = (phase, _) => phase == "undo" && Interlocked.Increment(ref faults) == 1
            ? new IOException("injected undo") : null;
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "drop.txt")], f.Target);
        var result = drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip, null).GetAwaiter().GetResult();
        Assert.IsTrue(result.Outcome is WorkspaceTransferOutcome.RolledBack or WorkspaceTransferOutcome.Failed, result.Outcome + ": " + result.Error);
        Assert.AreEqual("DROP", Fixture.Read(f.Source, "drop.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "drop.txt"));
    }

    [TestMethod]
    public void ReservedMetadataTargetIsNeverOverwritten()
    {
        using var f = new Fixture();
        // 模拟把另一个名为 .sidetto 的目录拖入公共根目录：目标元数据绝不能被覆盖。
        string sourceReserved = Path.Combine(f.Source, ".sidetto");
        Directory.CreateDirectory(sourceReserved);
        f.Write(sourceReserved, "workspace.json", "evil");
        f.Write(f.PublicRoot, ".sidetto/workspace.json", "good");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([sourceReserved], f.PublicRoot);
        Assert.IsNull(selection.Error);
        var result = drop.ExecuteAsync(selection, f.PublicRoot, targetIsPublicRoot: true, WorkspaceTransferMode.Move,
            WorkspaceConflictChoice.Overwrite, null).GetAwaiter().GetResult();
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual("good", Fixture.Read(f.PublicRoot, ".sidetto/workspace.json"));
        Assert.AreEqual("evil", Fixture.Read(f.Source, ".sidetto/workspace.json"));
    }

    [TestMethod]
    public void RecoveryRollsBackUncommittedAndCleansCommittedJournal()
    {
        using (var f = new Fixture())
        {
            string sourceFile = Path.Combine(f.Source, "a.txt");
            string targetFile = Path.Combine(f.Target, "a.txt");
            File.WriteAllText(targetFile, "A");
            string id = Guid.NewGuid().ToString("N");
            string txn = Path.Combine(f.Target, WorkspacePaths.TransactionPrefix + id);
            Directory.CreateDirectory(Path.Combine(txn, "rollback"));
            var journal = new WorkspaceTransferEngine.WorkspaceJournal
            {
                Id = id, SourceRoot = f.Source, TargetRoot = f.Target,
                RollbackDirectory = Path.Combine(txn, "rollback"),
                Operations = [new WorkspaceTransferEngine.JournalOperation
                {
                    Kind = "source-moved-target", SourcePath = sourceFile, TargetPath = targetFile,
                }],
            };
            string journalPath = f.Engine.JournalPath(id)!;
            File.WriteAllText(journalPath, JsonSerializer.Serialize(journal));
            f.Engine.RecoverPending();
            Assert.AreEqual("A", Fixture.Read(f.Source, "a.txt"));
            Assert.IsFalse(File.Exists(targetFile));
            Assert.IsFalse(File.Exists(journalPath));
            Assert.IsFalse(Directory.Exists(txn));
        }
        using (var f = new Fixture())
        {
            string id = Guid.NewGuid().ToString("N");
            string txn = Path.Combine(f.Target, WorkspacePaths.TransactionPrefix + id);
            Directory.CreateDirectory(Path.Combine(txn, "rollback"));
            File.WriteAllText(Path.Combine(txn, "rollback", "leftover.txt"), "x");
            f.Write(f.Target, "leftover.txt", "replacement");
            var journal = new WorkspaceTransferEngine.WorkspaceJournal
            {
                Id = id, SourceRoot = f.Source, TargetRoot = f.Target, Committed = true,
                RollbackDirectory = Path.Combine(txn, "rollback"),
                Operations = [new() { Kind = "target-backed-up", TargetPath = Path.Combine(f.Target, "leftover.txt"),
                    BackupPath = Path.Combine(txn, "rollback", "leftover.txt") }],
            };
            string journalPath = f.Engine.JournalPath(id)!;
            File.WriteAllText(journalPath, JsonSerializer.Serialize(journal));
            f.Engine.RecoverPending();
            Assert.IsFalse(File.Exists(journalPath));
            Assert.AreEqual("replacement", Fixture.Read(f.Target, "leftover.txt"));
            Assert.IsFalse(Directory.Exists(txn));
        }
    }
}
