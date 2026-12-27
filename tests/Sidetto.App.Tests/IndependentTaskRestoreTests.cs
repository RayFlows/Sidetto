// 文件职责：用临时备份和内存任务测试独立账户的托管与卸载恢复，不访问计划任务服务，不启动任何程序。
using System.Xml.Linq;
using Sidetto.StartupGate;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class IndependentTaskRestoreTests
{
    private const string Sid = "S-1-5-21-1000-2000-3000-1001";
    private const string Folder = @"\Fixture\";
    private const string Arguments = "--fixture \"local test\"";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Sidetto.TaskTests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string> _tasks = [];
    private string Gate => Path.Combine(_directory, "Sidetto.StartupGate.exe");
    private string Target => Path.Combine(_directory, "Sample.exe");

    /// <summary>仅清理本用例创建的唯一临时目录。</summary>
    [TestCleanup]
    public void Clear()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>模拟任务被托管后 Windows 返回的 XML，故意保留关闭状态、延迟、工作目录和动作编号。</summary>
    private string Prepare(string name, bool hasArguments = true)
    {
        Directory.CreateDirectory(_directory);
        string id = Guid.NewGuid().ToString("N");
        string file = Path.Combine(_directory, id + ".task");
        var original = new XElement(Ns + "Exec", new XAttribute("id", "Action"),
            new XElement(Ns + "Command", Target), hasArguments ? new XElement(Ns + "Arguments", Arguments) : null,
            new XElement(Ns + "WorkingDirectory", _directory));
        File.WriteAllText(file, new XElement("Original", new XAttribute("Folder", Folder), new XAttribute("Name", name),
            original).ToString(SaveOptions.DisableFormatting));
        PersonalTaskRestore.Track(file);
        _tasks[Folder + name] = new XElement(Ns + "Task",
            new XElement(Ns + "Principals", new XElement(Ns + "Principal", new XElement(Ns + "UserId", Sid),
                new XElement(Ns + "LogonType", "InteractiveToken"), new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(Ns + "Triggers", new XElement(Ns + "LogonTrigger", new XElement(Ns + "UserId", Sid),
                new XElement(Ns + "Delay", "PT10S"))),
            new XElement(Ns + "Settings", new XElement(Ns + "Enabled", false)),
            new XElement(Ns + "Actions", new XElement(Ns + "Exec", new XAttribute("id", "Action"),
                new XElement(Ns + "Command", Gate), new XElement(Ns + "Arguments", id),
                new XElement(Ns + "WorkingDirectory", _directory)))).ToString(SaveOptions.DisableFormatting);
        return file;
    }

    /// <summary>用内存读写代替任务服务；测试可以模拟任务在两次读取之间被外部修改。</summary>
    private List<string> Restore(Func<string, string, string>? read = null, Action<string, string, string>? update = null)
    {
        var failures = new List<string>();
        PersonalTaskRestore.RestoreTasks(PersonalTaskRestore.Backups(_directory), Sid, failures,
            read ?? ((folder, name) => _tasks[folder + name]), update ?? ((folder, name, xml) => _tasks[folder + name] = xml));
        return failures;
    }

    /// <summary>恢复时只替换原动作，保留 Windows 的启用状态、触发器、工作目录和动作编号。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RestoresOnlyTheOriginalAction(bool hasArguments)
    {
        string file = Prepare("A", hasArguments);
        var before = XDocument.Parse(_tasks[Folder + "A"]);
        before.Descendants(Ns + "Command").Single().Value = Target;
        var args = before.Descendants(Ns + "Arguments").Single();
        if (hasArguments) args.Value = Arguments;
        else args.Remove();
        Assert.IsEmpty(Restore());
        var after = XDocument.Parse(_tasks[Folder + "A"]);
        after.Descendants(Ns + "Exec").Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        Assert.IsTrue(XNode.DeepEquals(before, after));
        Assert.IsFalse(File.Exists(file));
        Assert.IsEmpty(PersonalTaskRestore.Backups(_directory));
        Assert.IsEmpty(Restore());
    }

    /// <summary>一份记录缺失、损坏或冲突时只保留这一项；补回原备份后可继续恢复。</summary>
    [TestMethod]
    [DataRow("missing")]
    [DataRow("marker")]
    [DataRow("tampered")]
    [DataRow("conflict")]
    public void RetainsBrokenBackupAndContinuesOtherTasks(string reason)
    {
        string file = Prepare("A");
        Prepare("B");
        string marker = Path.ChangeExtension(file, ".taskref");
        string conflict = Path.ChangeExtension(file, ".run");
        byte[] original = File.ReadAllBytes(file);
        byte[] digest = File.ReadAllBytes(marker);
        string before = _tasks[Folder + "A"];
        switch (reason)
        {
            case "missing": File.Delete(file); break;
            case "marker": File.Delete(marker); break;
            case "tampered": File.WriteAllText(file, File.ReadAllText(file).Replace("--fixture", "--tampered")); break;
            case "conflict": File.WriteAllText(conflict, "conflict"); break;
        }
        var failures = Restore();
        Assert.HasCount(1, failures);
        Assert.AreEqual(before, _tasks[Folder + "A"]);
        StringAssert.Contains(_tasks[Folder + "B"], "--fixture");
        Assert.AreEqual(file, PersonalTaskRestore.Backups(_directory).Single());
        File.Delete(conflict);
        File.WriteAllBytes(file, original);
        File.WriteAllBytes(marker, digest);
        Assert.IsEmpty(Restore());
        Assert.IsEmpty(PersonalTaskRestore.Backups(_directory));
    }

    /// <summary>未标记的冲突文件只由 Run 报告，丢失任务原件的编号也不能用另一份同名 Run 替代。</summary>
    [TestMethod]
    public void ConflictWithRunDoesNotInferAnotherTask()
    {
        string file = Prepare("A");
        string stem = Path.ChangeExtension(file, null);
        File.WriteAllText(stem + ".run", "fixture");
        File.Delete(file);
        Assert.Throws<IOException>(() => PersonalRestore.Backup(stem, [".run"]));
        File.Delete(stem + ".taskref");
        File.WriteAllText(file, "fixture");
        Assert.Throws<IOException>(() => PersonalRestore.Backup(stem, [".run"]));
        Assert.IsEmpty(PersonalTaskRestore.Backups(_directory));
        Assert.IsTrue(File.Exists(file));
    }

    /// <summary>用户、触发器或动作有任何歧义时，不覆盖应用更新过的任务，也不移除其原备份。</summary>
    [TestMethod]
    [DataRow("principal")]
    [DataRow("trigger")]
    [DataRow("elevated")]
    [DataRow("logonType")]
    [DataRow("extraAction")]
    [DataRow("extraTrigger")]
    [DataRow("command")]
    [DataRow("arguments")]
    [DataRow("workingDirectory")]
    public void RejectsChangedRegistration(string field)
    {
        string file = Prepare("A");
        var doc = XDocument.Parse(_tasks[Folder + "A"]);
        switch (field)
        {
            case "principal": doc.Descendants(Ns + "UserId").First().Value = Sid + "1"; break;
            case "trigger": doc.Descendants(Ns + "UserId").Last().Value = Sid + "1"; break;
            case "elevated": doc.Descendants(Ns + "RunLevel").Single().Value = "HighestAvailable"; break;
            case "logonType": doc.Descendants(Ns + "LogonType").Single().Value = "Password"; break;
            case "extraAction": doc.Descendants(Ns + "Actions").Single().Add(new XElement(Ns + "Exec")); break;
            case "extraTrigger": doc.Descendants(Ns + "Triggers").Single().Add(new XElement(Ns + "LogonTrigger")); break;
            case "command": doc.Descendants(Ns + "Command").Single().Value = Path.Combine(_directory, "Other.exe"); break;
            case "arguments": doc.Descendants(Ns + "Arguments").Single().Value = Guid.NewGuid().ToString("N"); break;
            case "workingDirectory": doc.Descendants(Ns + "WorkingDirectory").Single().Value += "\\Sub"; break;
        }
        _tasks[Folder + "A"] = doc.ToString();
        Assert.HasCount(1, Restore(update: (_, _, _) => Assert.Fail("任务已变化，不能覆盖。")));
        PersonalTaskRestore.Verify(file);
    }

    /// <summary>第二次回查发现变更时停止写入，服务丢失或拒绝更新也不尝试重新创建任务。</summary>
    [TestMethod]
    public void RejectsRacesAndMissingTasks()
    {
        string file = Prepare("A");
        int reads = 0;
        Assert.HasCount(1, Restore((folder, name) => ++reads == 1 ? _tasks[folder + name] : _tasks[folder + name].Replace("PT10S", "PT1S"),
            (_, _, _) => Assert.Fail("触发器已被其他程序更新。")));
        Assert.AreEqual(2, reads);
        var failures = Restore((_, _) => throw new FileNotFoundException(Arguments), (_, _, _) => Assert.Fail("不能重建任务。"));
        Assert.IsFalse(failures.Single().Contains(Arguments, StringComparison.Ordinal));
        PersonalTaskRestore.Verify(file);
    }

    /// <summary>回读失败时保留两份记录；重试发现动作已完整恢复时直接清理，不重复写入。</summary>
    [TestMethod]
    public void FailedVerificationKeepsBackupForRetry()
    {
        string file = Prepare("A");
        Assert.HasCount(1, Restore(update: (_, _, _) => { }));
        PersonalTaskRestore.Verify(file);
        int reads = 0;
        Assert.HasCount(1, Restore((folder, name) => ++reads == 3 ? throw new UnauthorizedAccessException() : _tasks[folder + name]));
        PersonalTaskRestore.Verify(file);
        Assert.IsEmpty(Restore(update: (_, _, _) => Assert.Fail("原动作已经恢复。")));
        Assert.IsEmpty(PersonalTaskRestore.Backups(_directory));
    }
}
