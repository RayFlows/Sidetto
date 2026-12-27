// 文件职责：用内存中的 Windows 权限描述符验证全机安装和更新选址，不创建目录或修改实际权限。
using System.Security.AccessControl;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class InstallationDirectoryTests
{
    /// <summary>个人版完成全机迁移后从新目录打开，原全机安装和修复仍须留在已登记目录。</summary>
    [TestMethod]
    public void RestartRequiresTheCompletedInstallation()
    {
        var folder = Directory.CreateTempSubdirectory("Sidetto-Installed-");
        var previous = new UpdateInstallation(@"D:\Apps\SideStage", "0.4.0-beta.1", false);
        var installed = new UpdateInstallation(folder.FullName, "0.4.0-beta.2", true);
        const string entry = "Sidetto.exe";
        string path = Path.Combine(folder.FullName, entry);
        try
        {
            Assert.Throws<IOException>(() => previous.RestartDirectory(installed, installed.Version, entry));
            File.WriteAllText(path, "fixture");
            Assert.AreEqual(folder.FullName, previous.RestartDirectory(installed, installed.Version, entry));
            Assert.Throws<IOException>(() => previous.RestartDirectory(installed, previous.Version, entry));
            Assert.Throws<IOException>(() => previous.RestartDirectory(installed with { Machine = false }, installed.Version, entry));
            Assert.Throws<IOException>(() => (previous with { Machine = true }).RestartDirectory(installed, installed.Version, entry));
            Assert.Throws<IOException>(() => installed.RestartDirectory(installed with { Machine = false }, installed.Version, entry));
        }
        finally { File.Delete(path); folder.Delete(); }
    }

    /// <summary>从权限样本还原 NTFS 的允许、拒绝和仅继承规则，不依赖运行测试的账户。</summary>
    private static DirectorySecurity Folder(string entries, string owner = "BA")
    {
        var folder = new DirectorySecurity();
        folder.SetSecurityDescriptorSddlForm($"O:{owner}G:BAD:P(A;;FA;;;BA)(A;;FA;;;SY){entries}");
        return folder;
    }

    /// <summary>上级目录只需允许通行，创建相邻文件或子目录不影响 Sidetto。安装目录自身必须能读、执行且不能被改写。</summary>
    [TestMethod]
    public void SharedParentCanAcceptOtherPrograms()
    {
        var shared = Folder("(A;;0x26;;;BU)(A;OICIIO;FA;;;AU)");
        Assert.AreEqual(0, DirectoryGuard.CheckAccess(shared, false));
        Assert.AreEqual(DirectoryGuard.CannotOpen, DirectoryGuard.CheckAccess(shared, true));
        var writable = Folder("(A;;0x1200af;;;AU)");
        Assert.AreEqual(0, DirectoryGuard.CheckAccess(writable, false));
        Assert.AreNotEqual(0, DirectoryGuard.CheckAccess(writable, true));
        Assert.AreEqual(0, DirectoryGuard.CheckAccess(DirectoryGuard.NewDirectory(), true));
    }

    /// <summary>只读可执行、可删除自身、可删除下一层和能改权限是四种不同的目录。</summary>
    [TestMethod]
    [DataRow("(A;;0x1200a9;;;BU)", 0)]
    [DataRow("(A;;0x1301bf;;;AU)", DirectoryGuard.ReplaceableParent)]
    [DataRow("(A;;0x1200e9;;;BU)", DirectoryGuard.ReplaceableParent)]
    [DataRow("(A;;0x1200a9;;;BU)(A;;WD;;;AU)", DirectoryGuard.EditableParent)]
    [DataRow("(A;;0x120089;;;BU)", DirectoryGuard.CannotOpen)]
    [DataRow("(A;;0x20;;;BU)(A;;GA;;;AU)", DirectoryGuard.ReplaceableParent)]
    public void ParentAccessExplainsTheRestriction(string entries, int expected) =>
        Assert.AreEqual(expected, DirectoryGuard.CheckAccess(Folder(entries), false));

    /// <summary>有明确拒绝项时按访问顺序处理。不能把另一个组的拒绝当作所有账户都受限。</summary>
    [TestMethod]
    public void DenyMustCoverTheGrant()
    {
        var denied = Folder("(D;;SD;;;WD)(A;;0x1301bf;;;AU)");
        Assert.AreEqual(0, DirectoryGuard.CheckAccess(denied, false));
        var other = Folder("(D;;SD;;;BG)(A;;0x1301bf;;;AU)");
        Assert.AreEqual(DirectoryGuard.ReplaceableParent, DirectoryGuard.CheckAccess(other, false));
        var inherited = Folder("(D;OICIIO;SD;;;WD)(A;;0x1301bf;;;AU)");
        Assert.AreEqual(DirectoryGuard.ReplaceableParent, DirectoryGuard.CheckAccess(inherited, false));
    }

    /// <summary>所有者是个人账户时，只有当前对象的 OWNER RIGHTS 能限制所有者隐含的权限修改权。</summary>
    [TestMethod]
    public void OwnerRightsAreEvaluatedOnEachObject()
    {
        const string owner = "S-1-5-21-11-22-33-1001";
        const string shared = "(A;;0x1200a9;;;BU)";
        Assert.AreNotEqual(0, DirectoryGuard.CheckAccess(Folder(shared, owner), false));
        Assert.AreNotEqual(0, DirectoryGuard.CheckAccess(Folder(shared + "(A;OICIIO;RC;;;OW)", owner), false));
        Assert.AreEqual(0, DirectoryGuard.CheckAccess(Folder(shared + "(A;;RC;;;OW)", owner), true));
        Assert.AreNotEqual(0, DirectoryGuard.CheckAccess(Folder(shared + "(A;;WD;;;OW)", owner), true));
    }

    /// <summary>原位置升级与修复沿用确认。换目录或上级权限变化后，即使风险类别没变也需要再次选择。</summary>
    [TestMethod]
    [DataRow("(A;;0x1301bf;;;AU)", DirectoryGuard.ReplaceableParent)]
    [DataRow("(A;;0x1200a9;;;BU)(A;;WD;;;AU)", DirectoryGuard.EditableParent)]
    public void ConfirmationIsScopedToTheSelectedLocationAndParentAccess(string entries, int warning)
    {
        const string target = @"D:\Apps\Tools\Sidetto";
        var select = new DirectoryGuard();
        Assert.AreEqual(0, select.InspectAccess(@"D:\Apps", Folder(entries), false));
        Assert.AreEqual(warning, select.PendingWarning(target, ""));
        string approval = select.Approval(target);
        var update = new DirectoryGuard();
        Assert.AreEqual(0, update.InspectAccess(@"d:\apps", Folder(entries), false));
        Assert.AreEqual(0, update.InspectAccess(@"d:\apps\tools", DirectoryGuard.NewDirectory(), false));
        Assert.AreEqual(0, update.InspectAccess(target, DirectoryGuard.NewDirectory(), true));
        Assert.AreEqual(0, update.PendingWarning(@"d:\apps\tools\sidetto\", approval));
        Assert.AreEqual(warning, update.PendingWarning(target + " Preview", approval));
        var changed = new DirectoryGuard();
        Assert.AreEqual(0, changed.InspectAccess(@"D:\Apps", Folder(entries + "(A;;WD;;;BU)"), false));
        Assert.AreEqual(warning, changed.PendingWarning(target, approval));
    }

    /// <summary>前一层可替换时还要检查后面的目录和文件，确认不能抵消不可通行或程序文件可写。</summary>
    [TestMethod]
    public void ParentWarningCannotOverrideAFileOrTraversalFailure()
    {
        const string target = @"D:\Apps\Tools\Sidetto";
        var guard = new DirectoryGuard();
        Assert.AreEqual(0, guard.InspectAccess(@"D:\Apps", Folder("(A;;0x1301bf;;;AU)"), false));
        string original = guard.Approval(target);
        Assert.AreEqual(DirectoryGuard.CannotOpen, guard.InspectAccess(@"D:\Apps\Tools", Folder("(A;;0x120089;;;BU)"), false));
        Assert.AreEqual(0, guard.InspectAccess(@"D:\Apps\Tools", Folder("(A;;0x1200a9;;;BU)(A;;WD;;;AU)"), false));
        Assert.AreEqual(DirectoryGuard.ReplaceableParent, guard.PendingWarning(target, original));
        Assert.AreEqual(1, guard.InspectAccess(target, Folder("(A;;0x1301bf;;;AU)"), true));
        var file = new FileSecurity();
        file.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;FA;;;BA)(A;;0x1200af;;;AU)");
        Assert.AreEqual(1, guard.InspectAccess(target + @"\Sidetto.exe", file, true));
    }
}
