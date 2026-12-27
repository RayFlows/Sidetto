// 文件职责：用模拟任务、应用包声明和离屏列表检查独立账户扫描、开关和传输范围，不访问计划任务服务。
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
using Sidetto.StartupGate;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    private const string StartupFixture = """
        {"Entries":[{"Source":"Task","Name":"Sample","Detail":"\\PrivateFolder\\","IconPath":"C:\\PrivateIcon.exe"},
                    {"Source":"Task","Name":"Sample","Detail":"\\OtherFolder\\"}],
         "Packages":{"Separate.1":[{"Source":"Package","Name":"Sample","Detail":"PrivateAppId","WindowsEnabled":true,
                                   "Fingerprint":"forged","Blocked":true}],"Empty":[]}}
        """;

    /// <summary>只有普通权限可写的个人任务可开关。主桌面凭本次编号操作，不能接触实际任务目录或包 ID。</summary>
    [TestMethod]
    public void StartupTasksKeepPrivateLocationsAndOnlyEditTheCurrentSnapshot()
    {
        int queries = 0, changes = 0, inspections = 0;
        var inventory = new IndependentStartupInventory(() => { queries++; return StartupInventory.Parse(StartupFixture); },
            seeds =>
            {
                inspections++;
                return [seeds[0] with { WindowsEnabled = true, Fingerprint = "PrivateStamp", Blocked = changes == 1,
                        RepeatPolicy = StartupRepeatPolicy.Queue },
                    seeds[1] with { WindowsEnabled = false, RequiresAdmin = true, Fingerprint = "OtherStamp",
                        ReadOnlyReason = UiText.UserNoAccess }];
            });
        var worker = new StartupProfileCommands(() => [], batch =>
        {
            var item = batch.Candidates.Single();
            Assert.AreEqual(@"\PrivateFolder\", item.Detail);
            Assert.AreEqual("PrivateStamp", item.Fingerprint);
            Assert.AreEqual(changes == 1, batch.Allowed);
            changes++;
            batch.Changed.Add(item with { Blocked = !item.Blocked });
        }, () => throw new AssertFailedException(), () => { }, inventory: inventory);
        var scan = new StartupProfileCommand(StartupProfileAction.Scan, 0, []);
        var reply = worker.Execute(scan);
        Assert.IsFalse(reply.Incomplete);
        string json = JsonSerializer.Serialize(reply);
        foreach (string forbidden in new[] { "Private", "OtherFolder", "OtherStamp", "forged" })
            Assert.IsFalse(json.Contains(forbidden, StringComparison.Ordinal));
        var rows = JsonSerializer.Deserialize<StartupProfileReply>(json)!.Entries(scan);
        Assert.HasCount(3, rows);
        Assert.AreEqual("0", new StartupRuleBatch(rows, false).Candidates.Single().Fingerprint);
        Assert.IsFalse(IndependentStartupTool.IsPersonalTask(rows[0]));
        Assert.AreEqual(StartupRepeatPolicy.Queue, rows[0].RepeatPolicy);
        Assert.AreEqual(UiText.UserNoAccess, rows[1].ReadOnlyReason);
        Assert.AreEqual(UiText.PackageManaged, rows[2].ReadOnlyReason);
        Assert.IsFalse(rows[2].Blocked);
        Assert.AreEqual(true, rows[2].WindowsEnabled);
        var close = new StartupProfileCommand(StartupProfileAction.Disable, 1, [0]);
        foreach (int index in new[] { 1, 2 })
            Assert.Throws<InvalidDataException>(() => worker.Execute(close with { Rows = [index] }));
        Assert.IsTrue(worker.Execute(close).Entries(close)[0].Blocked);
        Assert.Throws<InvalidDataException>(() => worker.Execute(close));
        var open = new StartupProfileCommand(StartupProfileAction.Enable, 2, [0]);
        Assert.IsFalse(worker.Execute(open).Entries(open)[0].Blocked);
        Assert.AreEqual((1, 3, 2), (queries, inspections, changes));
        worker.Execute(scan with { Revision = 3 });
        Assert.AreEqual(2, queries);
        var list = reply.Items!;
        Assert.Throws<InvalidDataException>(() => (list[0] with { Detail = @"\OtherFolder\" }).ToEntry(0));
        Assert.Throws<InvalidDataException>(() => (list[0] with { Repeat = (StartupRepeatPolicy)99 }).ToEntry(0));
        Assert.Throws<InvalidDataException>(() => (list[2] with { Identified = true }).ToEntry(2));
        Assert.Throws<InvalidDataException>(() => (list[2] with { Blocked = true }).ToEntry(2));
    }

    /// <summary>服务拒绝时仍列出应用包；下一次整个查询超时也不能沿用旧编号，个人 Run 和恢复入口仍然有效。</summary>
    [TestMethod]
    public void StartupTaskQueryFailureKeepsRunAndRestoreButRetiresPreviousRows()
    {
        int count = 0, restored = 0;
        var inventory = new IndependentStartupInventory(() => ++count == 1 ? StartupInventory.Parse(StartupFixture)
            : throw new TimeoutException(), _ => throw new UnauthorizedAccessException());
        var worker = new StartupProfileCommands(() => [new("CurrentUser", "Own", "Run (Registry64)", Fingerprint: "ok")],
            _ => Assert.Fail(), () => { restored++; return 0; }, () => { }, inventory: inventory);
        var scan = new StartupProfileCommand(StartupProfileAction.Scan, 0, []);
        var reply = worker.Execute(scan);
        var rows = reply.Entries(scan);
        Assert.IsTrue(reply.Incomplete);
        Assert.HasCount(4, rows);
        Assert.AreEqual(UiText.TaskUnreadable, rows[1].ReadOnlyReason);
        Assert.AreEqual(UiText.PackageManaged, rows[3].ReadOnlyReason);
        scan = scan with { Revision = 1 };
        var timeout = worker.Execute(scan);
        Assert.IsTrue(timeout.Incomplete);
        Assert.AreEqual("Own", timeout.Entries(scan).Single().Name);
        Assert.Throws<InvalidDataException>(() => worker.Execute(new(StartupProfileAction.Disable, 2, [1])));
        worker.Execute(new(StartupProfileAction.Restore, 2, []));
        Assert.AreEqual(1, restored);
        Assert.Throws<InvalidDataException>(() => StartupInventory.Parse(StartupFixture.Replace("Package\"", "Task\"")));
    }

    /// <summary>核实身份的助手可见同一组任务和应用包；失去会话证明时不显示未托管的登记。</summary>
    [STATestMethod]
    public void StartupTaskAssistantShowsSwitchesAndSeparatesReadOnlyEntries()
    {
        var inventory = new IndependentStartupInventory(() => StartupInventory.Parse(StartupFixture),
            seeds => [seeds[0] with { WindowsEnabled = true, Fingerprint = "own" },
                seeds[1] with { Fingerprint = "foreign", ReadOnlyReason = UiText.OtherTask }]);
        var entries = inventory.Read(true);
        using var editor = new IndependentStartupEditor("Test", new StartupRegistrations(personalOnly: true),
            () => throw new AssertFailedException());
        editor.Present(true, entries);
        Assert.AreEqual("own", All(editor).OfType<StartupAppRow>().Single().Entry.Fingerprint);
        Assert.IsTrue(All(editor).Any(row => row.Text == string.Format(UiText.ShowReadOnly, 2)));
        editor.Present(false, entries);
        Assert.IsEmpty(All(editor).OfType<StartupAppRow>());
    }

    /// <summary>直接走开关的 XML 判定。拒绝其他用户的触发器、管理员和系统任务；工作目录变化时保留备份。</summary>
    [TestMethod]
    public void StartupTaskDescriptionRequiresAnOrdinaryPersonalTaskAndMatchingBackup()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        var root = Directory.CreateTempSubdirectory("Sidetto.TaskDescription.");
        try
        {
            string directory = root.CreateSubdirectory(Dispatcher.IndependentDirectory).FullName;
            string target = Path.Combine(root.FullName, "sample.exe");
            File.WriteAllText(target, "fixture");
            using var tasks = new StartupTaskRules(directory, independent: true);
            var seed = new StartupEntry("Task", "Sample", @"\Fixture\");
            var xml = XDocument.Parse($"""
                <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                <Principals><Principal><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType></Principal></Principals>
                <Triggers><LogonTrigger/></Triggers>
                <Actions><Exec><Command>fixture</Command></Exec></Actions>
                </Task>
                """);
            var ns = xml.Root!.Name.Namespace;
            var action = xml.Descendants(ns + "Exec").Single();
            var command = action.Element(ns + "Command")!;
            command.Value = target;
            var trigger = xml.Descendants(ns + "LogonTrigger").Single();
            bool Editable() => IndependentStartupTool.IsPersonalTask(tasks.Describe(seed, xml, true));
            Assert.IsTrue(Editable());
            Assert.IsFalse(IndependentStartupTool.IsPersonalTask(tasks.Describe(seed, xml, false)));
            Assert.IsFalse(IndependentStartupTool.IsPersonalTask(tasks.Describe(seed with { Detail = @"\Microsoft\" }, xml, true)));
            trigger.Add(new XElement(ns + "UserId", sid + "1"));
            Assert.IsFalse(Editable());
            trigger.Element(ns + "UserId")!.Value = sid;
            var principal = xml.Descendants(ns + "Principal").Single();
            principal.Add(new XElement(ns + "RunLevel", "HighestAvailable"));
            Assert.IsFalse(Editable());
            principal.Element(ns + "RunLevel")!.Value = "LeastPrivilege";
            string id = Guid.NewGuid().ToString("N");
            string file = Path.Combine(directory, id + ".task");
            new XElement("Original", new XAttribute("Folder", seed.Detail), new XAttribute("Name", seed.Name),
                new XElement(action)).Save(file);
            command.Value = Path.Combine(directory, StartupRegistrations.GateName);
            action.Add(new XElement(ns + "Arguments", id));
            Assert.IsFalse(Editable());
            PersonalTaskRestore.Track(file);
            var managed = tasks.Describe(seed, xml, true);
            Assert.IsTrue(IndependentStartupTool.IsPersonalTask(managed), managed.ReadOnlyReason);
            Assert.IsTrue(managed.Blocked);
            action.Add(new XElement(ns + "WorkingDirectory", directory));
            Assert.IsFalse(Editable());
            Assert.IsTrue(File.Exists(file));
        }
        finally { root.Delete(recursive: true); }
    }
}
