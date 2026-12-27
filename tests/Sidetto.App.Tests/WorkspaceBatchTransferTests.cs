// 文件职责：用隔离的临时文件重现批量移动的重名、覆盖范围变化和部分完成，不访问实际工作区。
namespace Sidetto.App.Tests;

public sealed partial class WorkspaceTransferTests
{
    /// <summary>用户只看见已有的 y.txt 时，不能因为选择了覆盖而丢掉不同来源中的同名 x.txt。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BatchOverwriteNeverReplacesAnEarlierSource(bool crossVolume)
    {
        using var f = new Fixture(crossVolume);
        f.Write(f.Source, "A/x.txt", "first");
        f.Write(f.Source, "B/X.txt", "second");
        f.Write(f.Source, "C/y.txt", "third");
        f.Write(f.Target, "y.txt", "old");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "A/x.txt"), Path.Combine(f.Source, "B/X.txt"),
            Path.Combine(f.Source, "C/y.txt")], f.Target);
        var plan = drop.Plan(selection, f.Target, false, WorkspaceTransferMode.Move);
        Assert.HasCount(2, plan.Conflicts);
        Assert.IsTrue(plan.Conflicts.Any(c => c.Kind == WorkspaceConflictKind.Batch && c.RelativePath == "X.txt"));
        var blocked = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move,
            WorkspaceConflictChoice.Overwrite, null, approvedOverwrites: plan.Conflicts.ToHashSet());
        Assert.AreEqual(WorkspaceTransferOutcome.Failed, blocked.Outcome);
        Assert.AreEqual("first", Fixture.Read(f.Source, "A/x.txt"));
        Assert.AreEqual("second", Fixture.Read(f.Source, "B/X.txt"));
        Assert.AreEqual("third", Fixture.Read(f.Source, "C/y.txt"));
        Assert.AreEqual("old", Fixture.Read(f.Target, "y.txt"));
        Assert.IsFalse(Fixture.Exists(f.Target, "x.txt"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.JournalRoot));

        var renamed = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move,
            WorkspaceConflictChoice.Rename, null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, renamed.Outcome, renamed.Error);
        Assert.AreEqual(3, renamed.MovedOrCopied);
        Assert.AreEqual("first", Fixture.Read(f.Target, "x.txt"));
        Assert.AreEqual("second", Fixture.Read(f.Target, "X (1).txt"));
        Assert.AreEqual("third", Fixture.Read(f.Target, "y (1).txt"));
        Assert.AreEqual("old", Fixture.Read(f.Target, "y.txt"));
    }

    /// <summary>同名目录允许合并，但其下文件重名、文件与子目录同名都需要单独报告；跳过后保留相应来源。</summary>
    [TestMethod]
    public async Task MergedFoldersReportBatchConflictsAndKeepSkippedSources()
    {
        using var f = new Fixture();
        f.Write(f.Source, "A/project/src/item", "first");
        f.Write(f.Source, "B/project/src/item", "second");
        f.Write(f.Source, "A/project/asset", "file");
        f.Write(f.Source, "B/project/asset/data", "inside");
        f.Write(f.Source, "B/project/other", "other");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        var selection = drop.Prepare([Path.Combine(f.Source, "A/project"), Path.Combine(f.Source, "B/project")], f.Target);
        var plan = drop.Plan(selection, f.Target, false, WorkspaceTransferMode.Move);
        Assert.HasCount(2, plan.Conflicts);
        Assert.IsTrue(plan.Conflicts.All(c => c.Kind == WorkspaceConflictKind.Batch));
        var result = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move, WorkspaceConflictChoice.Skip, null);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.AreEqual(3, result.MovedOrCopied);
        Assert.AreEqual(2, result.Skipped);
        Assert.AreEqual("first", Fixture.Read(f.Target, "project/src/item"));
        Assert.AreEqual("file", Fixture.Read(f.Target, "project/asset"));
        Assert.AreEqual("other", Fixture.Read(f.Target, "project/other"));
        Assert.AreEqual("second", Fixture.Read(f.Source, "B/project/src/item"));
        Assert.AreEqual("inside", Fixture.Read(f.Source, "B/project/asset/data"));
    }

    /// <summary>复制开始后，同一路径下的目标也可能有新内容；回滚要恢复刚才被替换的版本。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TargetChangedDuringStagingIsRestoredInsteadOfOverwritten(bool folder)
    {
        using var f = new Fixture(crossVolume: true);
        f.Write(f.Source, "item", "src");
        f.Write(f.Target, folder ? "item/old" : "item", "old");
        string changed = folder ? "item/new" : "item";
        f.Engine.FaultInjector = (phase, _) =>
        {
            if (phase == "after-copy") f.Write(f.Target, changed, "new content");
            return null;
        };
        var result = f.Move(WorkspaceConflictChoice.Overwrite);
        Assert.AreEqual(WorkspaceTransferOutcome.RolledBack, result.Outcome, result.Error);
        Assert.AreEqual("src", Fixture.Read(f.Source, "item"));
        Assert.AreEqual("new content", Fixture.Read(f.Target, changed));
        if (folder) Assert.AreEqual("old", Fixture.Read(f.Target, "item/old"));
        Assert.IsEmpty(Directory.EnumerateFileSystemEntries(f.JournalRoot));
    }

    /// <summary>模拟编辑器在原文件已改名后继续写入；提交清理和重启恢复都必须保留新内容。</summary>
    [TestMethod]
    public void EditedBackupIsKeptAfterCommitAndRecovery()
    {
        using var f = new Fixture();
        f.Write(f.Source, "item", "source");
        f.Write(f.Target, "item", "old");
        string backup = "";
        f.Engine.FaultInjector = (phase, path) =>
        {
            if (phase == "cleanup")
            {
                backup = Path.Combine(path, "rollback", "item");
                File.AppendAllText(backup, " and edited");
            }
            return null;
        };
        var result = f.Move(WorkspaceConflictChoice.Overwrite);
        Assert.AreEqual(WorkspaceTransferOutcome.Succeeded, result.Outcome, result.Error);
        Assert.IsNotNull(result.CleanupWarning);
        f.Engine.RecoverPending(f.Logs.Add);
        Assert.AreEqual("old and edited", File.ReadAllText(backup));
        Assert.AreEqual("source", Fixture.Read(f.Target, "item"));
        Assert.IsNotEmpty(Directory.EnumerateFiles(f.JournalRoot));
    }

    /// <summary>两项之间取消和后一项回滚都要指出已完成的位置及未完成的来源。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InterruptedBatchReportsTheCommittedPart(bool cancel)
    {
        using var f = new Fixture();
        using var stop = new CancellationTokenSource();
        f.Write(f.Source, "a.txt", "first");
        f.Write(f.Source, "b.txt", "second");
        var drop = new WorkspaceDropService(f.Platform, f.Engine);
        string second = Path.Combine(f.Source, "b.txt");
        var selection = drop.Prepare([Path.Combine(f.Source, "a.txt"), second], f.Target);
        f.Engine.FaultInjector = (phase, path) =>
        {
            if (cancel && phase == "cleanup") stop.Cancel();
            return phase == "commit" && path == "b.txt" ? new IOException("second") : null;
        };
        var result = await drop.ExecuteAsync(selection, f.Target, false, WorkspaceTransferMode.Move,
            WorkspaceConflictChoice.Skip, null, stop.Token);
        Assert.AreEqual(cancel ? WorkspaceTransferOutcome.Canceled : WorkspaceTransferOutcome.Failed, result.Outcome);
        Assert.AreEqual(1, result.MovedOrCopied);
        StringAssert.Contains(result.Error!, f.Target);
        StringAssert.Contains(result.Error!, second);
        Assert.AreEqual("first", Fixture.Read(f.Target, "a.txt"));
        Assert.IsFalse(Fixture.Exists(f.Source, "a.txt"));
        Assert.AreEqual("second", File.ReadAllText(second));
        Assert.IsFalse(Fixture.Exists(f.Target, "b.txt"));
    }
}
