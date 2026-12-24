// 文件职责：测试工作区路径规则、配置读写与回退、原子写入、互斥锁和门面切换行为。
using System.Text.Json;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class WorkspaceConfigTests
{
    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.WorkspaceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [TestMethod]
    public void PathRulesRejectOverlapAndUnsupportedPaths()
    {
        Assert.AreEqual(WorkspacePathValidation.Valid, WorkspacePaths.ValidateSwitchTarget(@"C:\Old", @"D:\New"));
        Assert.AreEqual(WorkspacePathValidation.SameAsCurrent, WorkspacePaths.ValidateSwitchTarget(@"C:\Old\", @"c:\old"));
        Assert.AreEqual(WorkspacePathValidation.InsideCurrent, WorkspacePaths.ValidateSwitchTarget(@"C:\Old", @"C:\Old\Sub"));
        Assert.AreEqual(WorkspacePathValidation.ContainsCurrent, WorkspacePaths.ValidateSwitchTarget(@"C:\Old\Sub", @"C:\Old"));
        Assert.AreEqual(WorkspacePathValidation.TargetUnsupported, WorkspacePaths.ValidateSwitchTarget(@"C:\Old", @"\\server\share"));
        Assert.IsFalse(WorkspacePaths.IsSupportedLocalPath(@"\\.\C:\test"));
        Assert.IsTrue(WorkspacePaths.IsReservedName(".sidetto"));
        Assert.IsTrue(WorkspacePaths.IsReservedName(".sidetto-txn-abc"));
        Assert.AreEqual(@"C:\Users\Public\SidettoWorkspace", WorkspacePaths.DefaultRoot(@"C:\Users\Public\"));
        Assert.IsTrue(WorkspacePaths.ContainsFixedPublicRoot(@"C:\Users\Public", @"C:\Users\Public\SidettoWorkspace"));
        Assert.IsTrue(WorkspacePaths.ContainsFixedPublicRoot(@"C:\Users\Public\SidettoWorkspace", @"C:\Users\Public\SidettoWorkspace"));
        Assert.IsFalse(WorkspacePaths.ContainsFixedPublicRoot(@"C:\Users\Public\SidettoWorkspace\Child", @"C:\Users\Public\SidettoWorkspace"));
        Assert.IsFalse(WorkspacePaths.ContainsFixedPublicRoot(@"C:\Users\Public\Other", @"C:\Users\Public\SidettoWorkspace"));
    }

    [TestMethod]
    public async Task FirstLoadCreatesDefaultLayoutAndRoundTripsSwitch()
    {
        string root = NewRoot();
        try
        {
            var platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(root, "Public") };
            var security = new FakeWorkspaceSecurity();
            var logs = new List<string>();
            var store = new WorkspaceConfigStore(platform, security, new WorkspaceGate(),
                (message, _) => logs.Add(message));
            var location = await store.LoadAsync();
            Assert.AreEqual(WorkspacePaths.DefaultRoot(platform.PublicFolder), location.DefaultWorkspacePath);
            Assert.AreEqual(location.DefaultWorkspacePath, location.CurrentPath);
            Assert.IsFalse(location.UsingFallback);
            Assert.IsTrue(Directory.Exists(location.MetadataDirectory));
            Assert.IsTrue(File.Exists(location.ConfigPath));
            Assert.IsTrue(security.ProtectCalls > 0);

            string target = Path.Combine(root, "Custom");
            Directory.CreateDirectory(target);
            await store.SaveAsync(target);

            var reopened = await new WorkspaceConfigStore(platform, security, new WorkspaceGate(),
                (message, _) => logs.Add(message)).LoadAsync();
            Assert.AreEqual(target, reopened.CurrentPath);
            Assert.IsTrue(Directory.Exists(location.PublicRoot));
            Assert.IsTrue(File.Exists(location.ConfigPath));
            Assert.AreEqual(0, Directory.EnumerateFiles(location.MetadataDirectory, "*.tmp").Count());
            Assert.AreEqual(0, logs.Count, string.Join("\n", logs));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task CorruptConfigFallsBackAndQuarantines()
    {
        string root = NewRoot();
        try
        {
            var platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(root, "Public") };
            var logs = new List<string>();
            var store = new WorkspaceConfigStore(platform, new FakeWorkspaceSecurity(), new WorkspaceGate(),
                (message, _) => logs.Add(message));
            var first = await store.LoadAsync();
            File.SetAttributes(first.ConfigPath, FileAttributes.Normal);
            File.WriteAllText(first.ConfigPath, "{ broken json");
            var second = await new WorkspaceConfigStore(platform, new FakeWorkspaceSecurity(), new WorkspaceGate(),
                (message, _) => logs.Add(message)).LoadAsync();
            Assert.IsTrue(second.UsingFallback);
            Assert.AreEqual(second.DefaultWorkspacePath, second.CurrentPath);
            Assert.IsNotNull(second.LoadWarning);
            Assert.Contains(second.LoadWarning, logs);
            StringAssert.Contains(second.LoadWarning, first.ConfigPath);
            Assert.IsTrue(Directory.EnumerateFiles(second.MetadataDirectory, "workspace.json.corrupt-*").Any());
            Assert.IsTrue(Directory.Exists(second.PublicRoot));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task OfflineConfiguredPathIsPreservedAndInvalidPathRejected()
    {
        string root = NewRoot();
        try
        {
            var platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(root, "Public") };
            var store = new WorkspaceConfigStore(platform, new FakeWorkspaceSecurity(), new WorkspaceGate(), (_, _) => { });
            var location = await store.LoadAsync();
            string offline = Path.Combine(root, "OfflineDrive", "Work");
            await store.SaveAsync(offline);
            platform.DriveAvailable = false;
            var reloaded = await new WorkspaceConfigStore(platform, new FakeWorkspaceSecurity(), new WorkspaceGate(), (_, _) => { }).LoadAsync();
            Assert.AreEqual(offline, reloaded.CurrentPath);
            Assert.IsFalse(reloaded.UsingFallback);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(@"\\server\share"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(platform.PublicFolder));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(Path.Combine(location.MetadataDirectory, "inside")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task MetadataLinkIsRejected()
    {
        string root = NewRoot();
        try
        {
            var platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(root, "Public") };
            var defaultRoot = WorkspacePaths.DefaultRoot(platform.PublicFolder);
            platform.Links.Add(WorkspacePaths.MetadataDirectory(defaultRoot));
            var location = await new WorkspaceConfigStore(platform, new FakeWorkspaceSecurity(), new WorkspaceGate(), (_, _) => { }).LoadAsync();
            Assert.IsTrue(location.UsingFallback);
            Assert.AreEqual(UiText.WorkspaceMetadataLink, location.LoadWarning);
            Assert.IsFalse(Directory.Exists(location.MetadataDirectory));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task GateSerializesConcurrentWork()
    {
        string name = @"Local\Sidetto.Test.Gate." + Guid.NewGuid().ToString("N");
        var gate = new WorkspaceGate(name, timeout: TimeSpan.FromSeconds(5));
        int active = 0, maxActive = 0, total = 0;
        async Task Work() => await gate.RunAsync(() =>
        {
            int now = Interlocked.Increment(ref active);
            InterlockedMax(ref maxActive, now);
            Thread.Sleep(30);
            Interlocked.Decrement(ref active);
            Interlocked.Increment(ref total);
            return true;
        });
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Work()));
        Assert.AreEqual(1, maxActive);
        Assert.AreEqual(4, total);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
            Interlocked.CompareExchange(ref target, value, current);
    }

    /// <summary>再次打开已有工作区及新建账户后的刷新都只能查询，不为新账户写入目录权限。</summary>
    [TestMethod]
    public async Task LoadingAndRefreshingAnExistingWorkspaceNeverGrantsAccess()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            Directory.CreateDirectory(fixture.Store.PublicRoot);
            fixture.Security.DefaultAllowed = false;
            await fixture.Service.LoadAsync();
            var report = await fixture.Service.RefreshAfterAccountChangedAsync();
            Assert.AreEqual(2, report.Missing.Count);
            Assert.IsEmpty(fixture.Security.Grants);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ServiceSwitchMovesFilesKeepsPublicRootAndPersistsConfig()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            var location = await fixture.Service.LoadAsync();
            await File.WriteAllTextAsync(Path.Combine(location.CurrentPath, "shared.txt"), "hello");
            Directory.CreateDirectory(Path.Combine(location.CurrentPath, "Sub"));
            await File.WriteAllTextAsync(Path.Combine(location.CurrentPath, "Sub", "nested.txt"), "nested");
            string target = Path.Combine(root, "Target");
            Directory.CreateDirectory(target);

            var plan = await fixture.Service.PlanSwitchAsync(target, transferFiles: true, keepOriginal: false);
            Assert.IsNull(plan.Error);
            Assert.AreEqual(2, plan.FileCount);
            var result = await fixture.Service.SwitchAsync(new WorkspaceSwitchRequest(
                await fixture.Service.LoadAsync(), target, true, false, WorkspaceConflictChoice.Skip));
            Assert.IsTrue(result.Succeeded, result.Error);
            Assert.AreEqual(2, result.MovedOrCopied);
            Assert.IsTrue(File.Exists(Path.Combine(target, "shared.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(target, "Sub", "nested.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(location.CurrentPath, "shared.txt")));
            Assert.IsTrue(Directory.Exists(location.PublicRoot));
            Assert.IsTrue(File.Exists(location.ConfigPath));
            Assert.IsTrue(Directory.Exists(Path.Combine(location.PublicRoot, WorkspacePaths.MetadataFolderName)));
            Assert.AreEqual(target, fixture.Service.CurrentPath);
            var reloaded = await new WorkspaceConfigStore(fixture.Platform, fixture.Security, new WorkspaceGate(), (_, _) => { }).LoadAsync();
            Assert.AreEqual(target, reloaded.CurrentPath);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ServiceSwitchWithoutMigrationOnlyUpdatesConfig()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            var location = await fixture.Service.LoadAsync();
            string sourceFile = Path.Combine(location.CurrentPath, "keep.txt");
            await File.WriteAllTextAsync(sourceFile, "keep");
            string target = Path.Combine(root, "Target");
            Directory.CreateDirectory(target);
            var result = await fixture.Service.SwitchWithoutMigrationAsync(target);
            Assert.IsTrue(result.Succeeded, result.Error);
            Assert.IsTrue(File.Exists(sourceFile));
            Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(target).Count());
            Assert.AreEqual(target, fixture.Service.CurrentPath);
            Assert.IsTrue(Directory.Exists(location.PublicRoot));
            Assert.IsTrue(File.Exists(location.ConfigPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ServiceRejectsNonAdministratorAndMissingAccess()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            var location = await fixture.Service.LoadAsync();
            string target = Path.Combine(root, "Target");
            Directory.CreateDirectory(target);
            fixture.Platform.Administrator = false;
            var deniedAdmin = await fixture.Service.SwitchWithoutMigrationAsync(target);
            Assert.IsFalse(deniedAdmin.Succeeded);
            Assert.AreEqual(UiText.LocalAdminRequired, deniedAdmin.Error);
            fixture.Platform.Administrator = true;
            fixture.Security.DeniedSids.Add("S-1-5-21-test-own");
            var deniedAccess = await fixture.Service.SwitchWithoutMigrationAsync(target);
            Assert.IsFalse(deniedAccess.Succeeded);
            StringAssert.Contains(deniedAccess.Error, target);
            Assert.AreEqual(location.CurrentPath, fixture.Service.CurrentPath);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ServiceSwitchIsBlockedByLockedFileWithoutMutatingFiles()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            var location = await fixture.Service.LoadAsync();
            string sourceFile = Path.Combine(location.CurrentPath, "busy.txt");
            await File.WriteAllTextAsync(sourceFile, "busy");
            string target = Path.Combine(root, "Target");
            Directory.CreateDirectory(target);
            fixture.Locks.Handler = files => [new WorkspaceLockedFileInfo(files[0], ["app (PID 9)"])];
            var plan = await fixture.Service.PlanSwitchAsync(target, transferFiles: true, keepOriginal: false);
            Assert.IsTrue(plan.BlockedByLocks);
            Assert.AreEqual(1, plan.LockedFiles.Count);
            var result = await fixture.Service.SwitchAsync(new WorkspaceSwitchRequest(
                await fixture.Service.LoadAsync(), target, true, false, WorkspaceConflictChoice.Skip));
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(1, result.LockedFiles.Count);
            Assert.IsTrue(File.Exists(sourceFile));
            Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(target).Count());
            Assert.AreEqual(location.CurrentPath, fixture.Service.CurrentPath);
            fixture.Locks.Handler = null;
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task OpenFolderUsesInjectedOpenerAndFailsClearlyWhenUnavailable()
    {
        string root = NewRoot();
        try
        {
            var fixture = new ServiceFixture(root);
            var location = await fixture.Service.LoadAsync();
            fixture.Service.OpenCurrentFolder();
            Assert.AreEqual(location.CurrentPath, fixture.Opener.LastOpened);
            fixture.Platform.DriveAvailable = false;
            var error = Assert.Throws<InvalidOperationException>(() => fixture.Service.OpenCurrentFolder());
            StringAssert.Contains(error.Message, location.CurrentPath);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ExplorerArgumentsArePassedWithoutShellConcatenation()
    {
        string path = @"D:\Shared, Folder\With Space";
        var info = WindowsWorkspaceFolderOpener.CreateStartInfo(path);
        Assert.AreEqual("explorer.exe", info.FileName);
        Assert.IsFalse(info.UseShellExecute);
        Assert.HasCount(1, info.ArgumentList);
        Assert.AreEqual(path, info.ArgumentList[0]);
    }

    private sealed class ServiceFixture
    {
        internal FakeWorkspacePlatform Platform { get; }
        internal FakeWorkspaceSecurity Security { get; }
        internal WorkspaceConfigStore Store { get; }
        internal SharedWorkspaceService Service { get; }
        internal FakeWorkspaceFolderOpener Opener { get; } = new();
        internal FakeWorkspaceLockInspector Locks { get; } = new();
        internal WorkspaceTransferEngine Engine { get; }

        internal ServiceFixture(string root)
        {
            Platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(root, "Public") };
            Security = new FakeWorkspaceSecurity();
            var logs = new List<string>();
            Action<string, LogLevel> log = (message, _) => logs.Add(message);
            Store = new WorkspaceConfigStore(Platform, Security, new WorkspaceGate(), log);
            var desktop = new LoginAccount("Lin", Platform.Sid, "test");
            var own = new LoginAccount("Sidetto-Admin", "S-1-5-21-test-own", "test");
            var snapshot = new WorkspaceAccountSnapshot(
                [new WorkspaceAccount(desktop, true, true), new WorkspaceAccount(own, true)], null);
            var access = new WorkspaceAccessService(Platform, Security, () => snapshot, log);
            string publicRoot = WorkspacePaths.DefaultRoot(Platform.PublicFolder);
            Engine = new WorkspaceTransferEngine(Platform, Locks, log, Path.Combine(publicRoot, WorkspacePaths.MetadataFolderName, WorkspacePaths.TransactionFolderName), publicRoot);
            Service = new SharedWorkspaceService(Platform, Store, access, Engine, Opener, log);
        }
    }
}
