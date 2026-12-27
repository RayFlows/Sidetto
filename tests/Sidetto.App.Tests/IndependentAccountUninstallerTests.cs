// 文件职责：模拟卸载确认、启动项恢复、账户状态变化和删除失败。所有账户、凭据和清理操作都在内存中。
namespace Sidetto.App.Tests;

[TestClass]
public sealed class IndependentAccountUninstallerTests
{
    private readonly FakeAccounts _local = new();
    private readonly LoginAccount _first = new("First", "one", "test");
    private readonly LoginAccount _second = new("Second", "two", "test");
    private readonly List<string> _events = [];

    /// <summary>安排两个独立账户，桌面账户和密码永远不应被读取或清理。</summary>
    [TestInitialize]
    public void Prepare()
    {
        _local.Accounts.AddRange([_first, _second]);
        _local.Admins.Add(_first.Sid);
        _local.SelectedSid = _second.Sid;
    }

    /// <summary>所有系统调用替换为内存事件，验证实际的确认、复核及删除顺序。</summary>
    private IndependentAccountUninstaller Create(Func<int>? restore = null, Action<LoginAccount>? inspect = null,
        AccountCleanup? cleanup = null) =>
        new(_local, _local, new AccountVault(sid => new(() => throw new AssertFailedException(),
            () => throw new AssertFailedException(), _ => Assert.Fail(), () => _events.Add("credential:" + sid))),
            (account, _) => { _events.Add("check:" + account.Sid); inspect?.Invoke(account); },
            () => { _events.Add("restore"); return restore?.Invoke() ?? 0; }, cleanup);

    /// <summary>取消不恢复，保留只恢复。恢复失败时不调用 Windows 删除，不清除任何凭据。</summary>
    [TestMethod]
    [DataRow("cancel", 2, 0)]
    [DataRow("keep", 0, 1)]
    [DataRow("restoreFailure", 1, 1)]
    public void CancelKeepAndRestoreFailurePreserveAccounts(string scenario, int result, int restores)
    {
        var actual = Create(() => scenario == "restoreFailure" ? 1 : 0).Prepare(accounts =>
        {
            CollectionAssert.AreEqual(new[] { _first, _second }, accounts.ToArray());
            return scenario switch
            {
                "cancel" => UninstallChoice.Cancel,
                "keep" => UninstallChoice.Keep,
                _ => UninstallChoice.Delete
            };
        });
        Assert.AreEqual(result, actual.Code);
        Assert.AreEqual(result, IndependentAccountUninstaller.Finish(actual,
            (_, _) => throw new AssertFailedException(), () => Assert.Fail()));
        Assert.AreEqual(restores, _events.Count(s => s == "restore"));
        Assert.AreEqual(0, _local.DeleteAttempts);
        Assert.IsFalse(_events.Any(s => s.StartsWith("credential:")));
        Assert.AreEqual(_second.Sid, _local.SelectedSid);
        CollectionAssert.AreEqual(new[] { _first, _second }, _local.Accounts);
    }

    /// <summary>开始删除前，两个账户都要经过预检；开始每项时才进行最后一次确认。</summary>
    [TestMethod]
    public void PreflightAllThenRestoreThenRecheckEachAccount()
    {
        var result = Create().Prepare(_ => UninstallChoice.Delete);
        Assert.AreEqual(0, result.Code);
        CollectionAssert.AreEqual(new[] { "check:one", "check:two", "restore", "check:one", "credential:one",
            "check:two", "credential:two" }, _events);
        CollectionAssert.AreEqual(new[] { _first, _second }, result.Removed);
        Assert.IsEmpty(result.Remaining);
        Assert.AreEqual(_local.Desktop.Sid, _local.SelectedSid);
    }

    /// <summary>确认后同名换 SID、启动项恢复期间登录、已有用户占用或账户权限变化均停止。</summary>
    [TestMethod]
    [DataRow("sid")]
    [DataRow("login")]
    [DataRow("busy")]
    [DataRow("role")]
    [DataRow("secondRole")]
    public void ChangedTargetsNeverReceivePriorConfirmation(string change)
    {
        var service = Create(() =>
        {
            if (change == "login") _local.ChildSid = _first.Sid;
            if (change == "role") _local.Admins.Remove(_first.Sid);
            if (change == "secondRole") _local.Admins.Add(_second.Sid);
            return 0;
        }, account =>
        {
            if (change == "busy" && account == _second) throw new InvalidOperationException(UiText.LocalInUse);
        });
        var result = service.Prepare(_ =>
        {
            if (change == "sid") _local.Accounts[0] = _first with { Sid = "replaced" };
            return UninstallChoice.Delete;
        });
        Assert.AreEqual(IndependentAccountUninstaller.Stopped, result.Code);
        Assert.AreEqual(0, _local.DeleteAttempts);
        Assert.IsNotNull(result.Error);
        Assert.AreEqual(_second.Sid, _local.SelectedSid);
        if (change is "busy" or "sid") Assert.IsFalse(_events.Contains("restore"));
    }

    /// <summary>自动删除被拒后只在用户明确同意时打开账户列表，不重试删除，也不放行卸载。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ManualChoiceLeavesAccountsAndUninstallerStopped(bool accept)
    {
        var result = Create(inspect: _ => throw new InvalidOperationException(UiText.LocalInUse))
            .Prepare(_ => UninstallChoice.Delete);
        int opened = 0, prompts = 0;
        int code = IndependentAccountUninstaller.Finish(result, (details, offer) =>
        {
            prompts++;
            Assert.IsTrue(offer);
            StringAssert.Contains(details, UiText.LocalInUse);
            StringAssert.Contains(details, _first.Qualified);
            StringAssert.Contains(details, _second.Qualified);
            StringAssert.Contains(details, UiText.UninstallManualRemoval);
            return accept;
        }, () => opened++);
        Assert.AreEqual(IndependentAccountUninstaller.Stopped, code);
        Assert.AreEqual(1, prompts);
        Assert.AreEqual(accept ? 1 : 0, opened);
        Assert.AreEqual(0, _local.DeleteAttempts);
        CollectionAssert.AreEqual(new[] { "check:one" }, _events);
        CollectionAssert.AreEqual(new[] { _first, _second }, _local.Accounts);
    }

    /// <summary>恢复启动项异常时保留原始报告，不询问是否进入 Windows 删除账户。</summary>
    [TestMethod]
    public void StartupRestoreErrorDoesNotOfferManualDeletion()
    {
        var result = Create(() => throw new IOException("restore failed")).Prepare(_ => UninstallChoice.Delete);
        int code = IndependentAccountUninstaller.Finish(result, (details, offer) =>
        {
            Assert.IsFalse(offer);
            StringAssert.Contains(details, "restore failed");
            return true;
        }, () => Assert.Fail());
        Assert.AreEqual(IndependentAccountUninstaller.Stopped, code);
        Assert.AreEqual(0, _local.DeleteAttempts);
    }

    /// <summary>第一项成功、第二项系统拒绝时报告实际结果，下次重新确认时只列未删除项。</summary>
    [TestMethod]
    public void PartialRemovalDoesNotRepeatSuccessfulDeletion()
    {
        var result = Create(inspect: account =>
        {
            if (account == _second && _local.DeleteAttempts > 0) _local.RefuseDelete = true;
        }).Prepare(_ => UninstallChoice.Delete);
        Assert.AreEqual(IndependentAccountUninstaller.Stopped, result.Code);
        CollectionAssert.AreEqual(new[] { _first }, result.Removed);
        CollectionAssert.AreEqual(new[] { _second }, result.Remaining);
        Assert.IsTrue(result.OfferManualRemoval);
        Assert.IsFalse(_events.Contains("credential:two"));
        _local.RefuseDelete = false;
        var retry = Create().Prepare(list =>
        {
            Assert.AreEqual(_second, list.Single());
            return UninstallChoice.Delete;
        });
        Assert.AreEqual(0, retry.Code);
        Assert.AreEqual(1, _events.Count(s => s == "credential:one"));
        Assert.AreEqual(1, _events.Count(s => s == "credential:two"));
    }

    /// <summary>工作区权限撤销失败后，只重试原 SID 的失败目录；不重复清理凭据、偏好和壁纸。</summary>
    [TestMethod]
    public void CleanupRetryOnlyUsesFailedWorkAndNeverDeletesTheAccountAgain()
    {
        PendingAccountCleanup? pending = null;
        bool offline = true;
        var cleanup = new AccountCleanup(() => ["public", "project"], (folder, sid) =>
        {
            _events.Add("remove:" + folder + ":" + sid);
            if (folder == "project" && offline) throw new IOException();
        }, sid => { _events.Add("prefs:" + sid); return true; },
            sid => { _events.Add("image:" + sid); return true; }, work => pending = work);
        var result = Create(cleanup: cleanup).Prepare(_ => UninstallChoice.Delete);
        Assert.AreEqual(IndependentAccountUninstaller.Stopped, result.Code);
        Assert.AreEqual(_first, result.Removed.Single());
        Assert.AreEqual(_second, result.Remaining.Single());
        Assert.IsFalse(result.OfferManualRemoval);
        Assert.IsNotNull(pending);
        CollectionAssert.AreEqual(new[] { "project" }, pending.Folders);
        Assert.IsNotNull(result.Error);
        StringAssert.Contains(result.Error, "project");
        _local.SelectedSid = _second.Sid;
        var replacement = _first with { Sid = "new" };
        _local.Accounts.Add(replacement);
        offline = false;
        _events.Clear();
        cleanup.Complete(_local, pending, () => Assert.Fail(), retry: true);
        Assert.IsTrue(pending.Done);
        CollectionAssert.AreEqual(new[] { "remove:project:one" }, _events);
        Assert.AreEqual(1, _local.DeleteAttempts);
        Assert.AreEqual(_second.Sid, _local.SelectedSid);
        CollectionAssert.AreEqual(new[] { _second, replacement }, _local.Accounts);
    }
}
