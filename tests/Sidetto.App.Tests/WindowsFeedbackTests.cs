// 文件职责：核对环境检查中的版本字段和复制结果，使用内存替身，不碰系统剪贴板。
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class WindowsFeedbackTests
{
    private static readonly Version Running = new(10, 0, 26200);

    /// <summary>以当前界面语言输出完整内部版本号，不附带设备或账户字段。</summary>
    [TestMethod]
    [DataRow("zh-CN", "Windows 11 专业版", "Windows 11 专业版 25H2（26200.9457）")]
    [DataRow("en-US", "Windows 11 Pro", "Windows 11 Pro 25H2 (26200.9457)")]
    public void CopiesOnlyDisplayedSpecifications(string culture, string name, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var text = WindowsFeedback.Create(name, Running, "25H2", "26200", 9457)?.Specifications;
            Assert.IsNotNull(text);
            Assert.AreEqual(expected, text);
            var copies = new List<string>();
            Assert.AreEqual(UiText.WindowsSpecsCopied, WindowsFeedback.Copy(text, copies.Add));
            Assert.AreEqual(expected, copies.Single());
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    /// <summary>旧发行版本和真实的零修订号可用。字段缺失、类型不符、等待重启或夹带换行均不拼接。</summary>
    [TestMethod]
    public void DoesNotGuessARevisionOrMixBuilds()
    {
        var older = WindowsFeedback.Create("Windows 10 Pro", new Version(10, 0, 18363), "1909", "18363", 0)?.Specifications;
        Assert.IsNotNull(older);
        StringAssert.Contains(older, "18363.0");
        foreach (var revision in new object?[] { null, -1, "9457", 1.5 })
            Assert.IsNull(WindowsFeedback.Create("Windows 11", Running, "25H2", "26200", revision));
        foreach (var version in new object?[] { null, "", "25H3", "25H2\nextra", "%USERNAME%", 1234 })
            Assert.IsNull(WindowsFeedback.Create("Windows 11", Running, version, "26200", 9457));
        Assert.IsNull(WindowsFeedback.Create("Windows 11", Running, "25H2", "26100", 9457));
        Assert.IsNull(WindowsFeedback.Create("Windows 11", null, "25H2", "26200", 9457));
        Assert.IsNull(WindowsFeedback.Create("Windows 11\nextra", Running, "25H2", "26200", 9457));
    }

    /// <summary>25H2 的两个对照样本只作提示。按构建号再按修订号比较，不按字符串或单独的补丁号比较。</summary>
    [TestMethod]
    [DataRow("23H2", 22631, 5624, false)]
    [DataRow("24H2", 26100, 10251, false)]
    [DataRow("25H2", 26200, 8037, false)]
    [DataRow("25H2", 26200, 9457, false)]
    [DataRow("25H2", 26200, 9973, false)]
    [DataRow("25H2", 26200, 9974, true)]
    [DataRow("25H2", 26200, 10251, true)]
    [DataRow("25H2", 26300, 10251, true)]
    [DataRow("26H2", 28000, 1, true)]
    public void SeparateAccountGuidanceUsesTheFullBuild(string release, int build, int revision, bool supported)
    {
        var running = new Version(10, 0, build);
        var feedback = WindowsFeedback.Create("Windows 11", running, release, build.ToString(CultureInfo.InvariantCulture), revision);
        Assert.IsNotNull(feedback);
        StringAssert.Contains(feedback.Specifications, release);
        foreach (uint sku in new uint[] { 48, 161, 121, 4, 98, 99, 100, 101 })
        {
            var edition = new WindowsEdition("Windows 11", WindowsEdition.Classify(running, 1, sku, false), feedback);
            Assert.IsTrue(edition.SupportsDesktopAccount);
            Assert.AreEqual(supported, edition.SupportsSeparateAccount);
        }
    }

    /// <summary>版本不全时不猜补丁号，服务器和无法识别的产品也不套用桌面 Windows 的独立账户结论。</summary>
    [TestMethod]
    public void DoesNotExtrapolateAcrossProductsOrMissingVersions()
    {
        var feedback = WindowsFeedback.Create("Windows", Running, "25H2", "26200", 10251);
        Assert.IsNotNull(feedback);
        var client = new WindowsEdition("Windows", WindowsEdition.Classify(Running, 1, 48, false));
        Assert.IsTrue(client.SupportsDesktopAccount);
        Assert.IsFalse(client.SupportsSeparateAccount);
        var server = new WindowsEdition("Windows", WindowsEdition.Classify(Running, 3, 7, true), feedback);
        Assert.IsTrue(server.SupportsDesktopAccount);
        Assert.IsFalse(server.SupportsSeparateAccount);
        foreach (var mark in new[] { WindowsEdition.Classify(Running, 1, 0xFFFF, false), WindowsEdition.Classify(Running, 3, 7, false) })
        {
            var unknown = new WindowsEdition("Windows", mark, feedback);
            Assert.IsFalse(unknown.SupportsDesktopAccount || unknown.SupportsSeparateAccount);
        }
    }

    /// <summary>剪贴板被占用时不假报成功，用户再次点击即可重试。</summary>
    [TestMethod]
    public void BusyClipboardCanBeRetried()
    {
        const string specs = "Windows 11 Pro 25H2 (26200.9457)";
        var result = WindowsFeedback.Copy(specs, _ => throw new ExternalException("busy"));
        Assert.AreEqual(UiText.WindowsSpecsCopyFailed, result);
        Assert.AreEqual(UiText.WindowsSpecsCopied, WindowsFeedback.Copy(specs, value => Assert.AreEqual(specs, value)));
    }
}
