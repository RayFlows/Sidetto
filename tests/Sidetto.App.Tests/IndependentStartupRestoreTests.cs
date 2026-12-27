// 文件职责：使用临时登记、临时目录和无执行内容的目标文件，核对独立账户启动项的读写和恢复范围。
using Microsoft.Win32;
using Sidetto.StartupGate;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class IndependentStartupRestoreTests
{
    private readonly string _id = Guid.NewGuid().ToString("N");
    private string Root => Path.Combine(Path.GetTempPath(), "Sidetto.IndependentTests", _id);
    private string Key => @"Software\Sidetto.Tests\" + _id;
    private string Folder => Path.Combine(Root, "Startup");
    private string Target => Path.Combine(Root, "fixture.exe");
    private string Output => Path.Combine(Root, "output.txt");
    private string Arguments => $"/out \"{Output}\"";
    private StartupRegistrations Rules => new(Key, Path.Combine(Root, "Gate"), Folder, Path.Combine(Root, "common"));

    /// <summary>所有登记都位于临时测试子树，模拟文件只是文本，不启动任何代理或应用。</summary>
    [TestInitialize]
    public void SetUp()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Target, "fixture");
        using var run = Registry.CurrentUser.CreateSubKey(Key + @"\Run");
        run.SetValue("配置 A", $"\"{Target}\" {Arguments}", RegistryValueKind.ExpandString);
        run.SetValue("配置 B", $"\"{Target}\"");
    }

    /// <summary>仅清理本用例创建的唯一 GUID 树和目录。</summary>
    [TestCleanup]
    public void TearDown()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
    }

    private string IndependentGate => Path.Combine(Root, Dispatcher.IndependentDirectory);
    private StartupRegistrations IndependentRules => new(Key, IndependentGate, Folder, Path.Combine(Root, "common"), personalOnly: true);

    /// <summary>全关途中会话不再属于这个账户，后面的入口必须停下；原本已经接管的入口仍能还原。</summary>
    [TestMethod]
    public void BatchStopsWhenTheIndependentSessionChanges()
    {
        using var run = Registry.CurrentUser.OpenSubKey(Key + @"\Run", true)!;
        run.SetValue("配置 C", $"\"{Target}\"");
        var rules = IndependentRules;
        var close = new StartupRuleBatch(rules.ReadEntries(), false, switchesOnly: true);
        int checks = 0;
        close.Apply(rules, () => ++checks == 1);
        Assert.AreEqual(2, checks);
        Assert.AreEqual(1, close.Skipped);
        Assert.AreEqual(UiText.IndependentStartupUnavailable, close.Failures.Single());
        Assert.AreEqual(close.Changed.Single(), rules.ReadEntries().Single(item => item.Blocked));
        Assert.AreEqual(0, rules.RestoreAll());
        Assert.IsFalse(rules.ReadEntries().Any(item => item.Blocked));
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>两类账户都只批量切换可编辑项。Windows 后来禁用的项目仍可以单独恢复，不会被全开强启。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BulkSwitchesOnlyAffectEditableEntries(bool personal)
    {
        var rules = personal ? IndependentRules : Rules;
        Func<bool>? verify = personal ? () => true : null;
        var close = new StartupRuleBatch(rules.ReadEntries(), false, switchesOnly: true);
        close.Apply(rules, verify);
        Assert.HasCount(2, close.Changed);
        using var approval = Registry.CurrentUser.CreateSubKey(Key + @"\Explorer\StartupApproved\Run");
        byte[] disabled = [3, 0, 0, 0];
        approval.SetValue("配置 A", disabled);
        var open = new StartupRuleBatch(rules.ReadEntries(), true, switchesOnly: true);
        open.Apply(rules, verify);
        Assert.AreEqual("配置 B", open.Changed.Single().Name);
        Assert.AreEqual(1, open.Skipped);
        var restore = rules.ReadEntries().Single(item => item.Blocked);
        Assert.AreEqual("配置 A", restore.Name);
        Assert.AreEqual(false, rules.SetAllowed(restore, true).WindowsEnabled);
        CollectionAssert.AreEqual(disabled, (byte[])approval.GetValue("配置 A")!);
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>用临时个人登记代替真实桌面任务。恢复时以实际入口为准，未列入旧清单的规则也会还原。</summary>
    [TestMethod]
    public void RestoreOriginalUsesLiveRulesAndDropsOnlyTheOldSnapshot()
    {
        var rules = IndependentRules;
        var inventory = new StartupInventory(Path.Combine(Root, "Inventory"), rules);
        inventory.SavePreferences(new(true));
        var original = rules.ReadEntries().OrderBy(item => item.Name).ToArray();
        var first = rules.SetAllowed(original[0], false);
        inventory.Remember(new StartupSnapshot(StartupInventory.Schema, DateTimeOffset.Now, [first], []), first);
        rules.SetAllowed(original[1], false);
        Assert.IsNotNull(inventory.Cached());
        Assert.AreEqual(0, inventory.RestoreOriginal());
        Assert.IsNull(inventory.Cached());
        Assert.IsTrue(inventory.Preferences().OnLaunch);
        CollectionAssert.AreEqual(original, rules.ReadEntries().OrderBy(item => item.Name).ToArray());
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>展示快照被占用时仍能恢复真实规则。被锁住的旧行不能再次覆盖已恢复的命令。</summary>
    [TestMethod]
    public async Task BackgroundToggleAndRestoreDoNotDependOnCachedRows()
    {
        var rules = IndependentRules;
        string folder = Path.Combine(Root, "Inventory");
        var inventory = new StartupInventory(folder, rules);
        var before = rules.ReadEntries().OrderBy(item => item.Name).ToArray();
        var snapshot = new StartupSnapshot(StartupInventory.Schema, DateTimeOffset.Now, before, []);
        var toggle = new StartupRuleBatch([before[0]], false);
        var after = await inventory.ApplyAsync(snapshot, toggle, _ => throw new AssertFailedException("个人登记不需要修复任务。"));
        Assert.IsTrue(after.Entries[0].Blocked);
        Assert.AreEqual(before[1], after.Entries[1]);
        CollectionAssert.AreEqual(after.Entries, inventory.Cached()!.Entries);
        using var locked = File.OpenRead(Path.Combine(folder, "inventory.json"));
        Assert.AreEqual(0, inventory.RestoreOriginal());
        var stale = new StartupRuleBatch([after.Entries[0]], true);
        var unchanged = await inventory.ApplyAsync(after, stale, _ => throw new AssertFailedException("过期快照不应触发修复。"));
        Assert.AreSame(after, unchanged);
        Assert.IsNotNull(stale.FirstFailure);
        Assert.IsEmpty(stale.Changed);
        CollectionAssert.AreEqual(before, rules.ReadEntries().OrderBy(item => item.Name).ToArray());
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>扫描之后改变会话归属时，拒绝新增跳过规则，仍允许恢复已托管的个人入口。</summary>
    [TestMethod]
    public void EditingRequiresFreshProofButRestoringWorksOffline()
    {
        var rules = IndependentRules;
        var item = rules.ReadEntries().First();
        Assert.Throws<InvalidOperationException>(() => IndependentStartupTool.Change(rules, item, () => false));
        Assert.IsFalse(Directory.Exists(IndependentGate));
        var blocked = IndependentStartupTool.Change(rules, item, () => true);
        Assert.IsTrue(blocked.Blocked);
        var restored = IndependentStartupTool.Change(rules, blocked, () => throw new InvalidOperationException());
        Assert.IsFalse(restored.Blocked);
        Assert.AreEqual(item.Fingerprint, restored.Fingerprint);
    }

    /// <summary>即使伪造了界面快照，编辑器和写入层也都拒绝任务、全机登记和旧代理。</summary>
    [TestMethod]
    public void PersonalRulesDoNotEnumerateOrChangeOtherSources()
    {
        using var once = Registry.CurrentUser.CreateSubKey(Key + @"\RunOnce");
        once.SetValue("once", $"\"{Target}\"");
        string common = Directory.CreateDirectory(Path.Combine(Root, "common")).FullName;
        File.WriteAllText(Path.Combine(common, "fixture.txt"), "fixture");
        var rules = IndependentRules;
        var items = rules.ReadEntries().ToArray();
        Assert.HasCount(2, items);
        var item = items[0];
        foreach (var other in new[] {
            item with { Source = "LocalMachine" }, item with { Detail = "RunOnce (Registry64)" },
            item with { Source = "CommonStartup", Detail = "StartupFolder" }, item with { Source = "Task" },
            item with { LegacyGate = true }, item with { RequiresAdmin = true }
        })
        {
            Assert.Throws<InvalidOperationException>(() => IndependentStartupTool.Change(rules, other, () => true));
            Assert.Throws<IOException>(() => rules.SetAllowed(other, false));
        }
        Assert.IsFalse(Directory.Exists(IndependentGate));
    }

    /// <summary>单项恢复和卸载都拒绝有歧义的备份；一次恢复不会阻塞其余项目，修复后可重试。</summary>
    [TestMethod]
    public void ConflictStopsOnlyTheAffectedRegistrationAndRetainsItsBackup()
    {
        var rules = IndependentRules;
        foreach (var item in rules.ReadEntries().ToArray()) rules.SetAllowed(item, false);
        string backup = Directory.GetFiles(IndependentGate, "*.expand").Single();
        string conflict = Path.ChangeExtension(backup, ".run");
        File.WriteAllText(conflict, "conflicting backup");
        var blocked = rules.ReadEntries().Single(row => row.Name == "配置 A");
        Assert.Throws<IOException>(() => rules.SetAllowed(blocked, true));
        Assert.AreEqual(1, rules.RestoreAll());
        Assert.AreEqual("配置 A", rules.ReadEntries().Single(row => row.Blocked).Name);
        Assert.IsTrue(File.Exists(backup));
        StringAssert.Contains(File.ReadAllText(Path.Combine(IndependentGate, "restore-errors.txt")), "配置 A");
        File.Delete(conflict);
        Assert.AreEqual(0, rules.RestoreAll());
        Assert.IsFalse(rules.ReadEntries().Any(row => row.Blocked));
    }

    /// <summary>主程序和助手均不参与时，独立代理的恢复代码还原两种 Run 值和快捷方式，不运行原应用。</summary>
    [TestMethod]
    public void StandaloneRestorePreservesRegistryKindsAndShortcutBytes()
    {
        string link = Path.Combine(Folder, "fixture.lnk");
        StartupRegistrations.CreateLink(link, Target, Arguments);
        byte[] original = File.ReadAllBytes(link);
        var rules = IndependentRules;
        foreach (var entry in rules.ReadEntries().ToArray()) rules.SetAllowed(entry, false);
        Assert.HasCount(3, rules.ReadEntries().Where(item => item.Blocked));

        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
        using var run = Registry.CurrentUser.OpenSubKey(Key + @"\Run")!;
        Assert.AreEqual($"\"{Target}\" {Arguments}", run.GetValue("配置 A", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        Assert.AreEqual(RegistryValueKind.ExpandString, run.GetValueKind("配置 A"));
        Assert.AreEqual($"\"{Target}\"", run.GetValue("配置 B"));
        Assert.AreEqual(RegistryValueKind.String, run.GetValueKind("配置 B"));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(link));
        Assert.IsFalse(File.Exists(Output));
        Assert.IsEmpty(rules.ReadEntries().Where(item => item.Blocked));
        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
    }

    /// <summary>一份备份缺失或冲突时，其余条目照常恢复，补回原文件后可继续，不丢失原始内容。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StandaloneRestoreRetainsFailedEntryForRetry(bool conflicting)
    {
        var rules = IndependentRules;
        foreach (var entry in rules.ReadEntries().ToArray()) rules.SetAllowed(entry, false);
        string backup = Directory.GetFiles(IndependentGate, "*.expand").Single();
        byte[] original = File.ReadAllBytes(backup);
        string conflict = Path.ChangeExtension(backup, ".run");
        if (conflicting) File.WriteAllText(conflict, "fixture conflict");
        else File.Delete(backup);

        var failures = PersonalRestore.Restore(IndependentGate, Key, Folder);
        Assert.HasCount(1, failures);
        StringAssert.Contains(failures.Single(), "配置 A");
        Assert.AreEqual("配置 A", rules.ReadEntries().Single(item => item.Blocked).Name);
        Assert.IsFalse(File.Exists(Output));
        if (conflicting)
        {
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            File.Delete(conflict);
        }
        else File.WriteAllBytes(backup, original);

        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
        Assert.IsFalse(rules.ReadEntries().Any(item => item.Blocked));
    }

    /// <summary>应用自己替换过的 Run 和快捷方式保持原样，其余备份留下供人工找回。</summary>
    [TestMethod]
    public void StandaloneRestoreKeepsVendorChangesAndOrphanedBackups()
    {
        string link = Path.Combine(Folder, "fixture.lnk");
        StartupRegistrations.CreateLink(link, Target, Arguments);
        var rules = IndependentRules;
        foreach (var entry in rules.ReadEntries().ToArray()) rules.SetAllowed(entry, false);
        string runBackup = Directory.GetFiles(IndependentGate, "*.expand").Single();
        string linkBackup = Directory.GetFiles(IndependentGate, "*.lnk").Single();
        using var run = Registry.CurrentUser.OpenSubKey(Key + @"\Run", writable: true)!;
        string changed = $"\"{Target}\" /?";
        run.SetValue("配置 A", changed, RegistryValueKind.String);
        StartupRegistrations.CreateLink(link, Target, "/?");
        byte[] replacement = File.ReadAllBytes(link);

        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
        Assert.AreEqual(changed, run.GetValue("配置 A"));
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(link));
        Assert.IsTrue(File.Exists(runBackup) && File.Exists(linkBackup));
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>恢复只处理本目录生成的个人入口，其他代理、一次性入口和系统的启用状态保持原样。</summary>
    [TestMethod]
    public void StandaloneRestoreDoesNotFollowOtherGatesOrChangeWindowsApproval()
    {
        var independent = IndependentRules;
        independent.SetAllowed(independent.ReadEntries().Single(item => item.Name == "配置 A"), false);
        Rules.SetAllowed(Rules.ReadEntries().Single(item => item.Name == "配置 B"), false);
        using var run = Registry.CurrentUser.OpenSubKey(Key + @"\Run", writable: true)!;
        string wrapped = (string)run.GetValue("配置 A")!;
        string other = (string)run.GetValue("配置 B")!;
        run.SetValue("foreign", $"\"{Path.Combine(IndependentGate, StartupRegistrations.GateName)}\" ..\\outside");
        using var once = Registry.CurrentUser.CreateSubKey(Key + @"\RunOnce");
        once.SetValue("fixture", wrapped);
        using var approval = Registry.CurrentUser.CreateSubKey(Key + @"\Explorer\StartupApproved\Run");
        byte[] disabled = [3, 0, 0, 0];
        approval.SetValue("配置 A", disabled);

        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
        Assert.AreEqual(other, run.GetValue("配置 B"));
        Assert.AreEqual(wrapped, once.GetValue("fixture"));
        StringAssert.EndsWith((string)run.GetValue("foreign")!, "..\\outside");
        CollectionAssert.AreEqual(disabled, (byte[])approval.GetValue("配置 A")!);
        Assert.AreEqual(true, Rules.ReadEntries().Single(item => item.Name == "配置 B").Blocked);
    }

    /// <summary>缺失快捷方式备份时保留原入口，Run 条目仍恢复，原备份补回后可以重试。</summary>
    [TestMethod]
    public void StandaloneShortcutRestoreCanRetryWithoutStartingApplications()
    {
        string link = Path.Combine(Folder, "fixture.lnk");
        StartupRegistrations.CreateLink(link, Target, Arguments);
        byte[] original = File.ReadAllBytes(link);
        var rules = IndependentRules;
        foreach (var entry in rules.ReadEntries().ToArray()) rules.SetAllowed(entry, false);
        string backup = Directory.GetFiles(IndependentGate, "*.lnk").Single();
        File.Delete(backup);
        byte[] wrapper = File.ReadAllBytes(link);

        Assert.HasCount(1, PersonalRestore.Restore(IndependentGate, Key, Folder));
        CollectionAssert.AreEqual(wrapper, File.ReadAllBytes(link));
        Assert.AreEqual("Startup", rules.ReadEntries().Single(item => item.Blocked).Source);
        File.WriteAllBytes(backup, original);
        Assert.IsEmpty(PersonalRestore.Restore(IndependentGate, Key, Folder));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(link));
        Assert.IsFalse(File.Exists(Output));
    }

    /// <summary>卸载恢复当前账户的两套规则时，无论哪边失败，两边都会执行并向卸载器报告结果。</summary>
    [TestMethod]
    [DataRow(0, 0, 0)]
    [DataRow(1, 0, 1)]
    [DataRow(0, 1, 1)]
    [DataRow(1, 1, 1)]
    public void UninstallAttemptsBothCurrentUserStartupStores(int desktop, int independent, int expected)
    {
        var order = new List<string>();
        Assert.AreEqual(expected, IndependentStartupTool.RestoreCurrentStartup(() => { order.Add("desktop"); return desktop; },
            () => { order.Add("independent"); return independent; }));
        CollectionAssert.AreEqual(new[] { "desktop", "independent" }, order);
    }

    /// <summary>主桌面恢复遇到访问异常也不跳过独立规则，卸载器仍能收到失败状态。</summary>
    [TestMethod]
    public void UninstallStillAttemptsPersonalRecoveryAfterAnAccessError()
    {
        bool attempted = false;
        int result = IndependentStartupTool.RestoreCurrentStartup(() => throw new UnauthorizedAccessException(),
            () => { attempted = true; return 0; });
        Assert.IsTrue(attempted);
        Assert.AreEqual(1, result);
    }

    /// <summary>独立账户的一次恢复只移除它自己的代理，保留同一用户主桌面规则和其他应用。</summary>
    [TestMethod]
    public void PersonalOnlyUninstallRestoresIndependentStoreWithoutTouchingDesktopStore()
    {
        var independent = IndependentRules;
        Assert.IsFalse(independent.SupportsProtectedTasks);
        independent.SetAllowed(independent.ReadEntries().Single(item => item.Name == "配置 A"), false);
        Rules.SetAllowed(Rules.ReadEntries().Single(item => item.Name == "配置 B"), false);
        Assert.AreEqual(0, independent.RestoreAll());
        Assert.IsFalse(independent.ReadEntries().Any(item => item.Blocked));
        Assert.AreEqual("配置 B", Rules.ReadEntries().Single(item => item.Blocked).Name);
        Assert.IsFalse(File.Exists(Output));
    }
}
