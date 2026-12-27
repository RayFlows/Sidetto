// 文件职责：在每例独立的临时目录中验证异常记录只报告，不清理、不回滚其他项目。
using System.Text.Json;

namespace Sidetto.App.Tests;

public sealed partial class WorkspaceTransferTests
{
    /// <summary>只从同一权限对应的记录目录继续恢复。普通权限拖入时不能移动记录本身。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RecoveryUsesTheSamePrivilegeScopeAsTheOriginalTransfer(bool elevated)
    {
        using var f = new Fixture(crossVolume: true);
        string personal = Path.Combine(f.Root, "User", "WorkspaceTransactions");
        WorkspaceTransferEngine Start() => new(f.Platform, f.Locks, (_, _) => { }, f.JournalRoot,
            f.PublicRoot, personalJournalRoot: personal);
        f.Platform.Administrator = elevated;
        f.Write(f.Source, "file", "original");
        var first = Start();
        first.FaultInjector = (phase, _) => phase == "cleanup" ? new IOException() : null;
        var result = first.ExecuteCore(new(f.Source, f.Target, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip,
            SourceItemPath: Path.Combine(f.Source, "file")), null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome);
        string record = Directory.EnumerateFiles(elevated ? f.JournalRoot : personal, "*.json").Single();
        if (!elevated)
        {
            var plan = first.PlanCore(new(personal, f.Target, WorkspaceTransferMode.Move,
                WorkspaceConflictChoice.Skip, SourceItemPath: record));
            Assert.IsNotNull(plan.Error);
        }
        f.Platform.Administrator = !elevated;
        Start().RecoverPending();
        Assert.IsTrue(File.Exists(record));
        f.Platform.Administrator = elevated;
        Start().RecoverPending();
        Assert.IsFalse(File.Exists(record));
        Assert.AreEqual("original", Fixture.Read(f.Target, "file"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.Source));
    }

    /// <summary>提交配置期间用户可能已编辑项目，或在事务目录中放入自己的文件。保留原件和待核对记录。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ChangesAfterCommitKeepTheOriginalAndRecoveryRecord(bool edit)
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "file", "original");
        string path = "";
        var result = f.Move(WorkspaceConflictChoice.Overwrite, () =>
        {
            string txn = Directory.EnumerateDirectories(f.Target, WorkspacePaths.TransactionPrefix + "*").Single();
            path = edit ? Path.Combine(f.Target, "file") : Path.Combine(txn, "new.txt");
            File.WriteAllText(path, "new");
        });
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome);
        Assert.IsNotEmpty(f.Logs);
        string undo = Directory.EnumerateDirectories(f.Source, WorkspacePaths.UndoPrefix + "*").Single();
        StringAssert.Contains(result.CleanupWarning!, undo);
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual("new", File.ReadAllText(path));
        Assert.AreEqual("original", Fixture.Read(undo, "file"));
        Assert.IsNotEmpty(Directory.EnumerateFiles(f.JournalRoot));
    }

    /// <summary>写配置失败后能恢复原件，也不能顺手删除本次操作之外的内容。</summary>
    [TestMethod]
    public void RollbackDoesNotCleanForeignFiles()
    {
        using var f = new Fixture();
        f.Write(f.Source, "file", "original");
        var result = f.Move(WorkspaceConflictChoice.Overwrite, () =>
        {
            string txn = Directory.EnumerateDirectories(f.Target, WorkspacePaths.TransactionPrefix + "*").Single();
            f.Write(txn, "user", "keep");
            throw new IOException();
        });
        Assert.AreEqual(WorkspaceTransferOutcome.RollbackFailed, result.Outcome);
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual("original", Fixture.Read(f.Source, "file"));
        Assert.AreEqual("keep", Fixture.Read(result.RollbackResidue.Single(), "user"));
    }

    /// <summary>多项拖入即使最后一项正常完成，页面仍能收到前一项保留备份的提示。</summary>
    [TestMethod]
    public async Task DropCarriesPendingCleanupAcrossItems()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "one", "1");
        f.Write(f.Source, "second", "2");
        int cleanup = 0;
        f.Engine.FaultInjector = (phase, _) => phase == "cleanup" && ++cleanup == 1 ? new IOException() : null;
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "one"), Path.Combine(f.Source, "second")], f.Target, f.PublicRoot);
        var result = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip, null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome);
        Assert.AreEqual(2, result.MovedOrCopied);
        StringAssert.Contains(result.CleanupWarning!, WorkspacePaths.UndoPrefix);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void UntrustedRecoveryLeavesOriginalsNeighborsAndJournalIntact(bool committed)
    {
        foreach (var fault in new[] { "root", "neighbor", "undo", "parent", "id", "link", "unknown", "config", "backup", "ops", "shadow", "missing" })
        {
            using var f = new Fixture();
            string id = Guid.NewGuid().ToString("N");
            string txn = Path.Combine(f.Target, WorkspacePaths.TransactionPrefix + id);
            string rollback = Path.Combine(txn, "rollback");
            string neighbor = Path.Combine(f.Target, "other");
            Directory.CreateDirectory(rollback);
            string file = f.Engine.JournalPath(id)!;
            string project = Path.Combine(f.Target, "project.txt");
            var j = new WorkspaceTransferEngine.WorkspaceJournal
            {
                Id = id, SourceRoot = f.Source, TargetRoot = f.Target, Committed = committed, RollbackDirectory = rollback,
                Operations = [new() { Kind = "source-moved-target", TargetPath = project, SourcePath = Path.Combine(f.Source, "new.txt") }]
            };
            f.Write(f.Target, "project.txt", "project");
            f.Write(neighbor, "keep", "neighbor");
            f.Write(f.Root, "keep", "parent");
            f.Write(f.Source, "keep", "source");
            switch (fault)
            {
                case "root": j.RollbackDirectory = f.Target; break;
                case "neighbor": j.RollbackDirectory = neighbor; break;
                case "undo": j.UndoDirectory = f.Source; break;
                case "parent": j.StagingDirectory = Path.Combine(f.Target, "..", "Source"); break;
                case "id": j.Id = Guid.NewGuid().ToString("N"); break;
                case "link": f.Platform.Links.Add(txn); break;
                case "unknown": j.Operations.Add(new() { Kind = "unknown" }); break;
                case "config": j.ConfigPath = Path.Combine(neighbor, "keep"); break;
                case "backup": f.Write(rollback, "unrecorded", "original"); break;
                case "ops": j.Operations.Add(new() { Kind = "dir-created", TargetPath = f.Target }); break;
                case "missing": j.Id = Guid.NewGuid().ToString("N"); file = f.Engine.JournalPath(j.Id)!;
                    j.RollbackDirectory = Path.Combine(f.Target, WorkspacePaths.TransactionPrefix + j.Id, "rollback"); break;
                case "shadow": f.Write(txn, "unrelated", "user"); break;
            }
            File.WriteAllText(file, JsonSerializer.Serialize(j));
            f.Engine.RecoverPending(f.Logs.Add);
            Assert.IsTrue(File.Exists(file) && Directory.Exists(rollback), fault);
            Assert.AreEqual("project", Fixture.Read(f.Target, "project.txt"), fault);
            Assert.AreEqual("source", Fixture.Read(f.Source, "keep"), fault);
            Assert.AreEqual("parent", Fixture.Read(f.Root, "keep"), fault);
            Assert.AreEqual("neighbor", Fixture.Read(neighbor, "keep"), fault);
            Assert.IsFalse(Fixture.Exists(f.Source, "new.txt"), fault);
            Assert.HasCount(1, f.Logs, fault);
        }
    }

    [TestMethod]
    public void ConfigurationCannotBeDraggedFromMetadataToCustomWorkspace()
    {
        using var f = new Fixture();
        string config = WorkspacePaths.ConfigPath(f.PublicRoot);
        f.Write(f.PublicRoot, ".sidetto/workspace.json", "keep");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        Assert.IsNotNull(drop.Prepare([config], f.Target, f.PublicRoot).Error);
        var result = f.Engine.ExecuteCore(new(Path.GetDirectoryName(config)!, f.Target, WorkspaceTransferMode.Move,
            WorkspaceConflictChoice.Overwrite, SourceItemPath: config), null, default);
        Assert.AreEqual(WorkspaceTransferOutcome.Failed, result.Outcome);
        Assert.AreEqual("keep", File.ReadAllText(config));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void StagingDirectoryDoesNotAuthorizeRemovalOfAnUnrelatedFile(bool committed)
    {
        using var f = new Fixture();
        string id = Guid.NewGuid().ToString("N");
        string txn = Path.Combine(f.Target, WorkspacePaths.TransactionPrefix + id);
        string staged = Path.Combine(txn, "staged");
        f.Write(staged, "file", "only copy");
        f.Write(f.Source, "file", "other content");
        var journal = new WorkspaceTransferEngine.WorkspaceJournal
        {
            Id = id, Mode = WorkspaceTransferMode.Copy, SourceRoot = f.Source, TargetRoot = f.Target,
            Committed = committed, RollbackDirectory = Path.Combine(txn, "rollback"), StagingDirectory = staged,
        };
        string path = f.Engine.JournalPath(id)!;
        File.WriteAllText(path, JsonSerializer.Serialize(journal));
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual("only copy", Fixture.Read(staged, "file"));
        Assert.AreEqual("other content", Fixture.Read(f.Source, "file"));
        f.Write(f.Source, "file", "only copy");
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.IsFalse(File.Exists(path) || Directory.Exists(txn));
    }

    [TestMethod]
    public void SourceEditDuringCrossVolumeMovePreservesBothVersionsAndOldConfiguration()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "file", "original");
        f.Engine.FaultInjector = (phase, _) =>
        {
            if (phase == "after-copy") f.Write(f.Source, "file", "saved during transfer");
            return null;
        };
        var result = f.Move(WorkspaceConflictChoice.Overwrite, () => Assert.Fail("不得切换目录"));
        Assert.AreEqual(WorkspaceTransferOutcome.RollbackFailed, result.Outcome);
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual("saved during transfer", Fixture.Read(f.Source, "file"));
        Assert.AreEqual("original", Fixture.Read(f.Target, "file"));
        Assert.IsNotEmpty(Directory.EnumerateFiles(f.JournalRoot));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InterruptedCleanupKeepsOriginalIfDestinationChanged(bool changed)
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "file", "original");
        f.Engine.FaultInjector = (phase, _) => phase == "cleanup" ? new IOException("simulated") : null;
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, f.Move(WorkspaceConflictChoice.Overwrite).Outcome);
        string undo = Directory.EnumerateDirectories(f.Source, WorkspacePaths.UndoPrefix + "*").Single();
        if (changed) f.Write(f.Target, "file", "changed");
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual(changed, Directory.EnumerateFiles(f.JournalRoot).Any());
        Assert.AreEqual(changed, Directory.Exists(undo));
        if (changed) Assert.AreEqual("original", Fixture.Read(undo, "file"));
        Assert.AreEqual(changed ? "changed" : "original", Fixture.Read(f.Target, "file"));
    }

    [TestMethod]
    public void RollbackPreservesAnEditedCopyWhenConfigurationFails()
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "file", "original");
        var result = f.Move(WorkspaceConflictChoice.Overwrite, () =>
        {
            f.Write(f.Target, "file", "user edit");
            throw new IOException("simulated");
        });
        Assert.AreEqual(WorkspaceTransferOutcome.RollbackFailed, result.Outcome);
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual("original", Fixture.Read(f.Source, "file"));
        Assert.AreEqual("user edit", Fixture.Read(f.Target, "file"));
        Assert.IsNotEmpty(Directory.EnumerateFiles(f.JournalRoot));
    }
}
