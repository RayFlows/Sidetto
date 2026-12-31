// 文件职责：在离屏的真实 ActiveX 上核对普通远程桌面选项，全程不调用 Connect。
using System.Globalization;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidetto.Windows.RemoteDesktop;
using Sidetto.Windows.RemoteDesktop.Interop;

namespace Sidetto.Core.Tests.RemoteDesktop;

/// <summary>验证连接参数、独立路由与系统控件的安全配置。</summary>
[TestClass]
public sealed class RemoteRdpTests
{
    /// <summary>拒绝 URL、合并的端口、错误的账户格式和无效端口，不在报错中回显输入。</summary>
    [TestMethod]
    [DataRow("", 3389, "fixture", "")]
    [DataRow("rdp://private.example", 3389, "fixture", "")]
    [DataRow("private.example:3390", 3389, "fixture", "")]
    [DataRow("private.example/path", 3389, "fixture", "")]
    [DataRow("bad name", 3389, "fixture", "")]
    [DataRow("pc", 0, "fixture", "")]
    [DataRow("pc", 65536, "fixture", "")]
    [DataRow("pc", -1, "fixture", "")]
    [DataRow("pc", 3389, " ", "")]
    [DataRow("pc", 3389, @"ORG\fixture", "OTHER")]
    [DataRow("pc", 3389, @"ORG\dept\fixture", "")]
    [DataRow("pc", 3389, "fixture\0value", "")]
    [DataRow("pc", 3389, "fixture", "a\nb")]
    public void RejectsInvalidInput(string server, int port, string user, string domain)
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() =>
            new RemoteRdpProfile(server, port, user, domain, false, false));
        Assert.IsFalse(error.Message.Contains("fixture", StringComparison.Ordinal));
        Assert.IsFalse(error.Message.Contains("private.example", StringComparison.Ordinal));
    }

    /// <summary>允许单独的域、带域的账户名和 UPN。重连时仅替换输入选项。</summary>
    [TestMethod]
    [DataRow("pc", 1, @"  ORG\fixture ", "", "fixture", "ORG")]
    [DataRow("192.0.2.10", 65535, "fixture", " ORG ", "fixture", "ORG")]
    [DataRow("2001:db8::1", 3390, "fixture@example.test", null, "fixture@example.test", "")]
    [DataRow("server.example.test", 3389, "fixture", "", "fixture", "")]
    [DataRow("pc", 3389, @"AzureAD\fixture@example.test", "", "fixture@example.test", "AzureAD")]
    public void ProfileKeepsTheSameEndpointAndIdentity(string server, int port, string user, string? domain,
        string expectedUser, string expectedDomain)
    {
        var profile = new RemoteRdpProfile($" {server} ", port, user, domain, false, true);
        var next = profile.WithInput(true, false);
        Assert.AreEqual(server, next.Server);
        Assert.AreEqual(port, next.Port);
        Assert.AreEqual(expectedUser, next.UserName);
        Assert.AreEqual(expectedDomain, next.Domain);
        Assert.IsTrue(profile.RelativeMouseMode && !profile.ShareClipboard);
        Assert.IsTrue(!next.RelativeMouseMode && next.ShareClipboard);
        Assert.IsFalse(next.ToString()!.Contains("fixture", StringComparison.Ordinal));
    }

    /// <summary>在本机预览控件已准备的同时创建远程实例，核对自定义端口、两项输入开关和登录保护。</summary>
    [STATestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void RemoteControlUsesItsOwnTargetAndInputOptions(bool shareClipboard, bool relativeMouse)
    {
        using var host = new Panel { Visible = false };
        using var local = new ChildSessionPreviewControl { ShareClipboard = !shareClipboard };
        host.Controls.Add(local);
        local.PreparePreview();
        var child = local.GetOcx()!;
        using (var remote = new RemoteRdpPreviewControl())
        {
            host.Controls.Add(remote);
            var profile = new RemoteRdpProfile("pc.example.test", 43389, @"ORG\fixture", null, shareClipboard, relativeMouse);
            remote.Prepare(profile);
            var client = remote.GetOcx()!;
            var settings = RdpActiveX.Read(client, "AdvancedSettings9")!;
            Assert.AreNotSame(child, client);
            Assert.IsFalse(IsChild(client));
            Assert.AreEqual("pc.example.test", RdpActiveX.Read(client, "Server"));
            Assert.AreEqual(43389, RdpActiveX.Read(settings, "RDPPort"));
            Assert.AreEqual("fixture", RdpActiveX.Read(client, "UserName"));
            Assert.AreEqual("ORG", RdpActiveX.Read(client, "Domain"));
            Assert.AreEqual(true, RdpActiveX.Read(settings, "EnableCredSspSupport"));
            Assert.AreEqual(true, RdpActiveX.Read(settings, "NegotiateSecurityLayer"));
            Assert.AreEqual(true, RdpActiveX.Read(settings, "PublicMode"));
            Assert.AreEqual(2, Convert.ToInt32(RdpActiveX.Read(settings, "AuthenticationLevel"), CultureInfo.InvariantCulture));
            Assert.AreEqual(false, RdpActiveX.Read(settings, "EnableAutoReconnect"));
            Assert.AreEqual(shareClipboard, remote.ReadClipboardSetting());
            Assert.AreEqual(relativeMouse, RdpActiveX.Read(settings, "RelativeMouseMode"));
            Assert.AreEqual((short)0, RdpActiveX.Read(client, "Connected"));
            remote.Disconnect();
        }
        Assert.IsTrue(IsChild(child));
        Assert.AreEqual("localhost", RdpActiveX.Read(child, "Server"));
        Assert.AreEqual(!shareClipboard, RdpActiveX.Read(RdpActiveX.Read(child, "AdvancedSettings9")!, "RedirectClipboard"));
        Assert.AreEqual(RdpPreviewConnectionState.Disconnected, local.GetConnectionState());
    }

    /// <summary>仅读取控件的路由标志，不通过测试写入目标。</summary>
    private static bool IsChild(object client)
    {
        ((IMsRdpExtendedSettings)client).GetProperty("ConnectToChildSession", out object value);
        return (bool)value;
    }
}
