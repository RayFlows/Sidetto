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
            var text = WindowsFeedback.Format(name, Running, "25H2", "26200", 9457);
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
        var older = WindowsFeedback.Format("Windows 10 Pro", new Version(10, 0, 18363), "1909", "18363", 0);
        Assert.IsNotNull(older);
        StringAssert.Contains(older, "18363.0");
        foreach (var revision in new object?[] { null, -1, "9457", 1.5 })
            Assert.IsNull(WindowsFeedback.Format("Windows 11", Running, "25H2", "26200", revision));
        foreach (var version in new object?[] { null, "", "25H3", "25H2\nextra", "%USERNAME%", 1234 })
            Assert.IsNull(WindowsFeedback.Format("Windows 11", Running, version, "26200", 9457));
        Assert.IsNull(WindowsFeedback.Format("Windows 11", Running, "25H2", "26100", 9457));
        Assert.IsNull(WindowsFeedback.Format("Windows 11", null, "25H2", "26200", 9457));
        Assert.IsNull(WindowsFeedback.Format("Windows 11\nextra", Running, "25H2", "26200", 9457));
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
