// 文件职责：以随机临时登记、临时目录及离屏控件验证独立账户的只读来源和个人开关互不混用。
using Microsoft.Win32;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>同名的个人 Run、一次性、策略和公共启动项分别保留来源，只有个人项能进入批量操作。</summary>
    [TestMethod]
    public void StartupAdditionalInventorySeparatesSharedAndPersonalRules()
    {
        string key = _key + @"\Additional";
        var root = Directory.CreateTempSubdirectory("Sidetto.SharedStartup.");
        try
        {
            string target = Path.Combine(root.FullName, "sample.exe");
            File.WriteAllText(target, "fixture");
            const string name = "sample.txt";
            foreach (string kind in new[] { "Run", "RunOnce", @"Policies\Explorer\Run" })
            {
                using var entry = Registry.CurrentUser.CreateSubKey(key + "\\" + kind);
                entry.SetValue(name, $"\"{target}\"");
            }
            string shared = root.CreateSubdirectory("common").FullName;
            File.WriteAllText(Path.Combine(shared, name), "fixture");
            File.WriteAllText(Path.Combine(shared, "desktop.ini"), "fixture");
            var rules = new StartupRegistrations(key, Path.Combine(root.FullName, "gate"),
                Path.Combine(root.FullName, "personal"), shared, personalOnly: true);
            var personal = rules.ReadEntries().Single();
            var extra = IndependentStartupTool.ReadAdditional(rules).ToArray();
            Assert.HasCount(3, extra);
            Assert.AreEqual(true, personal.WindowsEnabled);
            Assert.AreEqual(UiText.SetupTask, extra.Single(x => x.Detail == "RunOnce (Registry64)").ReadOnlyReason);
            Assert.AreEqual(UiText.ManagedByPolicy, extra.Single(x => x.Detail == @"Policies\Explorer\Run (Registry64)").ReadOnlyReason);
            Assert.IsTrue(extra.Where(x => x.Source == "CurrentUser").All(x => x.WindowsEnabled == null));
            Assert.AreEqual(true, extra.Single(x => x.Source == "CommonStartup").WindowsEnabled);
            foreach (var item in extra)
            {
                Assert.AreEqual(name, item.Name);
                Assert.IsNull(item.Fingerprint);
                Assert.IsFalse(item.Blocked);
                Assert.IsFalse(string.IsNullOrWhiteSpace(item.ReadOnlyReason));
                Assert.Throws<InvalidOperationException>(() => IndependentStartupTool.Change(rules, item, () => true));
            }
            var batch = new StartupRuleBatch([personal, .. extra], allowed: false);
            Assert.AreSame(personal, batch.Candidates.Single());
            Assert.AreEqual(3, batch.Skipped);
            Assert.AreEqual(personal, rules.ReadEntries().Single());
            Assert.IsFalse(Directory.Exists(rules.GateDirectory));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
            root.Delete(recursive: true);
        }
    }

    /// <summary>全机 32 位和 64 位来源可以显示系统禁用状态，但不能伪装成个人开关或混入任务。</summary>
    [STATestMethod]
    public void StartupAdditionalRowsRequireVerifiedAssistantAndNeverExposeSwitches()
    {
        var machine = new StartupEntry("LocalMachine", "Sample", "Run (Registry32)",
            ReadOnlyReason: UiText.SharedEntry, WindowsEnabled: false);
        var other = machine with { Detail = "Run (Registry64)", WindowsEnabled = true };
        Assert.IsTrue(IndependentStartupTool.IsAdditional(machine));
        Assert.IsTrue(IndependentStartupTool.IsAdditional(other));
        foreach (var invalid in new[]
        {
            machine with { Source = "CurrentUser" }, machine with { Detail = "RunOnce (Registry32)" },
            machine with { Source = "Task" }, machine with { ReadOnlyReason = null },
            machine with { Blocked = true }, machine with { Fingerprint = "0" }, machine with { RequiresAdmin = true }
        })
            Assert.IsFalse(IndependentStartupTool.IsAdditional(invalid));

        using var editor = new IndependentStartupEditor("Example", new StartupRegistrations(personalOnly: true),
            () => throw new AssertFailedException("离屏展示不查询真实会话。"));
        editor.Present(true, [machine, other, machine with { Fingerprint = "0", Blocked = true }]);
        var rows = All(editor).OfType<SettingsActionRow>().ToArray();
        Assert.IsTrue(rows.Any(row => row.Text == string.Format(UiText.ShowReadOnly, 2)));
        Assert.IsFalse(rows.Single(row => row.Text == UiText.DisableAll).Enabled);
        Assert.IsFalse(rows.Single(row => row.Text == UiText.EnableAll).Enabled);
        Assert.IsEmpty(All(editor).OfType<StartupAppRow>());
        editor.Present(false, [machine, other]);
        Assert.IsFalse(All(editor).Any(row => row.Text == string.Format(UiText.ShowReadOnly, 2)));
        Assert.IsEmpty(All(editor).OfType<StartupAppRow>());
    }
}
