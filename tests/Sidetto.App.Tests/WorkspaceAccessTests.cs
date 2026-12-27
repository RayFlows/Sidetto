// 文件职责：测试工作区访问服务逐账户权限报告、授权、账户同步、清理与真实 Window 安全探测。
using System.Security.AccessControl;
using System.Security.Principal;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class WorkspaceAccessTests
{
    private static WorkspaceAccountSnapshot Snapshot() => new(
    [
        new(new LoginAccount("Lin", "S-desktop", "PC"), true, true),
        new(new LoginAccount("Sidetto-Admin", "S-admin", "PC"), true),
        new(new LoginAccount("Sidetto-Standard", "S-standard", "PC"), false),
    ], null);

    private static (WorkspaceAccessService Service, FakeWorkspacePlatform Platform, FakeWorkspaceSecurity Security, List<string> Logs)
        Create(string? root = null)
    {
        string publicRoot = Path.Combine(root ?? Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests"), Guid.NewGuid().ToString("N"), "Public");
        var platform = new FakeWorkspacePlatform { PublicFolder = publicRoot, Administrator = true };
        var security = new FakeWorkspaceSecurity();
        var logs = new List<string>();
        var service = new WorkspaceAccessService(platform, security, Snapshot, (message, _) => logs.Add(message));
        return (service, platform, security, logs);
    }

    [TestMethod]
    public async Task ReportListsSpecificMissingAccounts()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var (service, _, security, _) = Create(root);
            security.DeniedSids.Add("S-standard");
            var report = await service.CheckAsync(root);
            Assert.IsFalse(report.AllAllowed);
            Assert.AreEqual(3, report.Accounts.Count);
            Assert.AreEqual(1, report.Missing.Count);
            Assert.AreEqual("Sidetto-Standard", report.Missing[0].Account.Account.Name);
            string message = WorkspaceAccessService.ReportMissing(report);
            StringAssert.Contains(message, root);
            StringAssert.Contains(message, "Sidetto-Standard");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task GrantIsRejectedWhenNotElevatedAndSucceedsThenRechecks()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var (service, platform, security, logs) = Create(root);
            security.DefaultAllowed = false;
            security.Access[root] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "current" };
            var before = await service.CheckAsync(root);
            Assert.IsFalse(before.AllAllowed);
            platform.Administrator = false;
            var denied = await service.GrantAsync(before);
            Assert.IsFalse(denied.Succeeded);
            Assert.AreEqual(UiText.LocalAdminRequired, denied.Error);

            platform.Administrator = true;
            var grant = await service.GrantAsync(before);
            Assert.IsTrue(grant.Succeeded, grant.Error);
            Assert.IsTrue(grant.Report!.AllAllowed);
            Assert.IsTrue(security.Grants.Any(item => item.Directory == root &&
                !item.Sids.Contains("S-desktop") && item.Sids.Contains("S-admin") && item.Sids.Contains("S-standard")));
            Assert.IsFalse(security.Grants.SelectMany(item => item.Sids).Any(sid => sid == "current"));
            Assert.IsTrue(logs.Count == 0, string.Join("\n", logs));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task GrantFailureReturnsErrorAndMissingReportStaysVisible()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var (service, _, security, logs) = Create(root);
            security.DefaultAllowed = false;
            var before = await service.CheckAsync(root);
            security.GrantError = new InvalidOperationException("deny ace");
            var result = await service.GrantAsync(before);
            Assert.IsFalse(result.Succeeded);
            StringAssert.Contains(result.Error, root);
            Assert.IsTrue(logs.Any(line => line.Contains("deny ace")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task RecheckDoesNotGrantAndAccountRemovalCleansBoth()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests", Guid.NewGuid().ToString("N"));
        string current = Path.Combine(root, "Current");
        string publicRoot = Path.Combine(root, "Public");
        Directory.CreateDirectory(current);
        Directory.CreateDirectory(publicRoot);
        try
        {
            var (service, _, security, _) = Create(root);
            security.DefaultAllowed = true;
            var check = await service.RecheckAsync(current);
            Assert.IsTrue(check.Succeeded);
            Assert.IsEmpty(security.Grants);
            await service.RemoveAccountAsync(current, publicRoot, "S-new");
            Assert.IsTrue(security.Removals.Any(item => item.Directory == WorkspacePaths.Normalize(current) && item.Sid == "S-new"));
            Assert.IsTrue(security.Removals.Any(item => item.Directory == WorkspacePaths.Normalize(publicRoot) && item.Sid == "S-new"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task SnapshotProblemBlocksCheckAndGrant()
    {
        var platform = new FakeWorkspacePlatform { PublicFolder = Path.Combine(Path.GetTempPath(), "Sidetto.AccessTests", Guid.NewGuid().ToString("N")) };
        var security = new FakeWorkspaceSecurity();
        var service = new WorkspaceAccessService(platform, security,
            () => new WorkspaceAccountSnapshot([], UiText.OwnerMismatch), (_, _) => { });
        string dir = Path.GetTempPath();
        var report = await service.CheckAsync(dir);
        Assert.AreEqual(UiText.OwnerMismatch, report.Error);
        var grant = await service.GrantAsync(report);
        Assert.IsFalse(grant.Succeeded);
        Assert.AreEqual(UiText.OwnerMismatch, grant.Error);
    }

    /// <summary>用户确认时只列出一个标准账户，不能据此给新账户或后来失去权限的管理员授权。</summary>
    [TestMethod]
    public async Task ChangedAccountOrExpandedScopeRequiresNewConsent()
    {
        var (service, _, security, _) = Create();
        security.DeniedSids.Add("S-standard");
        var report = await service.CheckAsync(Path.GetTempPath());
        Assert.AreEqual(1, report.Missing.Count);
        var changed = report with { Accounts = report.Accounts.Skip(1).ToArray() };
        Assert.IsFalse((await service.GrantAsync(changed)).Succeeded);
        security.DeniedSids.Add("S-admin");
        Assert.IsFalse((await service.GrantAsync(report)).Succeeded);
        security.DeniedSids.Clear();
        Assert.IsTrue((await service.GrantAsync(report)).Succeeded);
        Assert.IsEmpty(security.Grants);
    }

    /// <summary>账户查询阻塞时调用方仍能继续；权限检查期间若原账户已被移除，不再提交授权。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BlockedSnapshotDoesNotBlockCallerOrGrantToChangedAccounts(bool grant)
    {
        var (original, platform, security, _) = Create();
        security.DeniedSids.Add("S-standard");
        var consent = await original.CheckAsync(Path.GetTempPath());
        Assert.AreEqual(1, consent.Missing.Count);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        int reads = 0;
        var service = new WorkspaceAccessService(platform, security, () =>
        {
            var snapshot = Snapshot();
            if (++reads > 1) return snapshot with { Accounts = snapshot.Accounts.Take(2).ToArray() };
            entered.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return snapshot;
        }, (_, _) => { });

        async Task<string?> RunAsync() => grant
            ? (await service.GrantAsync(consent)).Error
            : (await service.CheckAsync(consent.TargetPath)).Error;

        var pending = RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(pending.IsCompleted);
        }
        finally { resume.Set(); }
        Assert.AreEqual(grant ? UiText.LocalChanged : null, await pending);
        Assert.IsEmpty(security.Grants);
    }

    [TestMethod]
    public void WindowsSecurityChecksAndGrantsCurrentUserOnTempDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "Sidetto.SecuritySmoke", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            string sid = identity.User!.Value;
            var security = new WindowsWorkspaceSecurity();
            var current = security.Check(root, null, "current");
            Assert.IsTrue(current.Allowed, current.Reason);
            var bySid = security.Check(root, sid, "current-by-sid");
            Assert.IsTrue(bySid.Allowed, bySid.Reason);

            int before = CountExplicitRules(root, sid);
            security.GrantModify(root, [sid]);
            int afterFirst = CountExplicitRules(root, sid);
            security.GrantModify(root, [sid]);
            int afterSecond = CountExplicitRules(root, sid);
            Assert.AreEqual(afterFirst, afterSecond, "重复授权必须幂等");
            Assert.IsTrue(afterFirst >= before);
            security.RemoveExplicitSid(root, sid);
            Assert.IsTrue(CountExplicitRules(root, sid) <= before);
            Assert.IsTrue(security.Check(root, null, "current").Allowed);
        }
        finally { Directory.Delete(root, true); }
    }

    private static int CountExplicitRules(string directory, string sid)
    {
        var sidValue = new SecurityIdentifier(sid);
        var rules = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(true, false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference is SecurityIdentifier identity && identity.Equals(sidValue))
            .ToArray();
        return rules.Length;
    }
}
