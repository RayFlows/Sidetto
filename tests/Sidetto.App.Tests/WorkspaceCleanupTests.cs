// 文件职责：在本次创建的临时目录中验证未打开工作区时的 SID 清理。权限和账户均为内存替身。
namespace Sidetto.App.Tests;

[TestClass]
public sealed class WorkspaceCleanupTests
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Sidetto.Cleanup.");
    private readonly FakeWorkspaceSecurity _security = new();
    private readonly FakeWorkspacePlatform _platform = new();
    private WorkspaceConfigStore _config = null!;
    private WorkspaceAccessService _access = null!;
    private string _project = null!;

    /// <summary>建立仅本次使用的模拟公共目录和自定义工作区。</summary>
    [TestInitialize]
    public void Prepare()
    {
        _platform.PublicFolder = Path.Combine(_root.FullName, "Public");
        _project = Path.Combine(_root.FullName, "Project");
        Directory.CreateDirectory(_project);
        File.WriteAllText(Path.Combine(_project, "document.txt"), "keep this");
        _config = new(_platform, _security, new WorkspaceGate(), (_, _) => { });
        _access = new(_platform, _security, () => throw new AssertFailedException(), (_, _) => { });
    }

    /// <summary>仅清理当前测试生成的目录；模拟链接不创建文件系统重解析点。</summary>
    [TestCleanup]
    public void Cleanup() => _root.Delete(recursive: true);

    /// <summary>删除前不调用 LoadAsync，不创建公共目录、修复权限或移动项目资料。</summary>
    [TestMethod]
    public async Task UnopenedWorkspaceUsesPersistedPathAndCleansBothDirectories()
    {
        Assert.IsEmpty(_config.CleanupPathsCore());
        Assert.IsFalse(Directory.Exists(_config.PublicRoot));
        await _config.SaveAsync(_project);
        foreach (var directory in new[] { _config.PublicRoot, _project })
            _security.Access[directory] = ["old", "other"];
        int writes = _security.ProtectCalls;
        var engine = new WorkspaceTransferEngine(_platform, new FakeWorkspaceLockInspector(), (_, _) => { },
            WorkspacePaths.TransactionsDirectory(_config.PublicRoot), _config.PublicRoot);
        var service = new SharedWorkspaceService(_platform, _config, _access, engine, new FakeWorkspaceFolderOpener(), (_, _) => { });
        Assert.IsNull(service.Current);
        await service.RemoveAccountAsync("old");
        Assert.IsNull(service.Current);
        Assert.AreEqual(writes, _security.ProtectCalls);
        Assert.AreEqual(2, _security.Removals.Count);
        Assert.AreEqual("other", _security.Access[_config.PublicRoot].Single());
        Assert.AreEqual("other", _security.Access[_project].Single());
        Assert.AreEqual("keep this", File.ReadAllText(Path.Combine(_project, "document.txt")));
    }

    /// <summary>离线状态和路径变成链接时不声称已清理，不触碰目录中的其他内容。</summary>
    [TestMethod]
    public async Task OfflineAndRedirectedPathsAreReportedWithoutRemoval()
    {
        await _config.SaveAsync(_project);
        _platform.DriveAvailable = false;
        Assert.Contains(_project, _config.CleanupPathsCore());
        var offline = Assert.Throws<InvalidOperationException>(() => _access.RemoveAccountAccess(_project, _config.PublicRoot, "old"));
        Assert.AreEqual(UiText.WorkspaceDriveOffline, offline.Message);
        _platform.DriveAvailable = true;
        _platform.Links.Add(_root.FullName);
        var redirected = Assert.Throws<InvalidOperationException>(() => _access.RemoveAccountAccess(_project, _config.PublicRoot, "old"));
        Assert.AreEqual(UiText.WorkspaceReparsePoint, redirected.Message);
        Assert.IsEmpty(_security.Removals);
        Assert.AreEqual("keep this", File.ReadAllText(Path.Combine(_project, "document.txt")));
    }

    /// <summary>配置损坏时阻止删除前的目录快照，不替换、不隔离原配置。</summary>
    [TestMethod]
    public async Task CorruptConfigIsNotReplacedDuringAccountCleanup()
    {
        await _config.SaveAsync(_project);
        string file = WorkspacePaths.ConfigPath(_config.PublicRoot);
        File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllText(file, "{");
        Assert.Throws<InvalidDataException>(() => _config.CleanupPathsCore());
        Assert.AreEqual("{", File.ReadAllText(file));
        Assert.IsEmpty(_security.Removals);
    }
}
