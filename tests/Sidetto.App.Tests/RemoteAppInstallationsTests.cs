/*
 * 文件职责：用临时目录模拟远控客户端的安装记录，检查自定义目录、图标索引和卸载残留。
 */
namespace Sidetto.App.Tests;

[TestClass]
public sealed class RemoteAppInstallationsTests
{
    /// <summary>在同一个带空格的目录里，按客户端文件分别判断各款软件。</summary>
    [TestMethod]
    public void RegisteredFolderMustStillContainClient()
    {
        var folder = Directory.CreateTempSubdirectory("Sidetto Remote Apps ");
        try
        {
            string client = Path.Combine(folder.FullName, "ToDesk.exe");
            string icon = $"\"{client}\",-2";
            Assert.IsFalse(RemoteAppInstallations.HasClient("ToDesk.exe", icon));
            File.WriteAllBytes(client, []);
            Assert.IsTrue(RemoteAppInstallations.HasClient("ToDesk.exe", icon));
            Assert.IsTrue(RemoteAppInstallations.HasClient("ToDesk.exe", client));
            Assert.IsTrue(RemoteAppInstallations.HasClient("ToDesk.exe", $"\"{client}\" --runservice"));
            Assert.IsTrue(RemoteAppInstallations.HasClient("ToDesk.exe", $"\"{folder.FullName}\"", directory: true));
            Assert.IsFalse(RemoteAppInstallations.HasClient("AweSun.exe", icon));
            File.Delete(client);
            Assert.IsFalse(RemoteAppInstallations.HasClient("ToDesk.exe", folder.FullName, directory: true));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>UU 的服务与客户端可以分别位于安装目录和 bin 子目录。</summary>
    [TestMethod]
    public void UuServiceLocatesClientUnderBin()
    {
        var folder = Directory.CreateTempSubdirectory("Sidetto Remote Apps ");
        try
        {
            string service = $"\"{folder.FullName}\\GameViewerService.exe\" --service";
            Assert.IsFalse(RemoteAppInstallations.HasClient("GameViewer.exe", service));
            var bin = folder.CreateSubdirectory("bin");
            File.WriteAllBytes(Path.Combine(bin.FullName, "GameViewer.exe"), []);
            Assert.IsTrue(RemoteAppInstallations.HasClient("GameViewer.exe", service));
        }
        finally { folder.Delete(true); }
    }
}
