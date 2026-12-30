// 文件职责：核对反馈文本的字段、打开顺序和失败提示，使用内存替身，不碰系统剪贴板和浏览器。
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class WindowsFeedbackTests
{
    private static readonly Version Running = new(10, 0, 26200);

    /// <summary>以当前界面语言输出完整内部版本号，不附带设备或账户字段。</summary>
    [TestMethod]
    [DataRow("zh-CN", "Windows 11 专业版", "Windows 11 专业版 25H2（操作系统内部版本 26200.9457）")]
    [DataRow("en-US", "Windows 11 Pro", "Windows 11 Pro 25H2 (OS build 26200.9457)")]
    public void CopiesOnlySpecsThenOpensFixedTemplate(string culture, string name, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var text = WindowsFeedback.Format(name, Running, "25H2", "26200", 9457);
            var actions = new List<string>();
            var error = WindowsFeedback.Report(text, actions.Add, _ => throw new AssertFailedException(), actions.Add);
            Assert.IsNull(error);
            CollectionAssert.AreEqual(new[] { expected, "https://github.com/RayFlows/Sidetto/issues/new?template=01-bug-report.yml" }, actions);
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

    /// <summary>规格不完整时跳过复制，剪贴板被占用时不假报成功。两种情况下都须明确同意才打开表单。</summary>
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void AsksBeforeContinuingWithoutCopy(bool missing, bool accept)
    {
        int copies = 0, warnings = 0, opened = 0;
        string? result = WindowsFeedback.Report(missing ? null : "example", _ =>
        {
            copies++;
            throw new ExternalException("busy");
        }, message =>
        {
            warnings++;
            Assert.AreEqual(missing ? UiText.WindowsSpecsMissing : UiText.WindowsSpecsCopyFailed, message);
            return accept;
        }, url =>
        {
            Assert.AreEqual(1, warnings);
            Assert.AreEqual(WindowsFeedback.FormUrl, url);
            opened++;
        });
        Assert.IsNull(result);
        Assert.AreEqual(missing ? 0 : 1, copies);
        Assert.AreEqual(1, warnings);
        Assert.AreEqual(accept ? 1 : 0, opened);
    }

    /// <summary>浏览器打开失败时给出可手动使用的固定链接，区分剪贴板里是否已有规格。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void BrowserFailureKeepsCopyStatus(bool complete)
    {
        var result = WindowsFeedback.Report(complete ? "specs" : null, _ => { }, _ => true,
            _ => throw new Win32Exception("private details"));
        string message = complete ? UiText.FeedbackCopiedNoBrowser : UiText.FeedbackNoBrowser;
        Assert.AreEqual(string.Format(message, WindowsFeedback.FormUrl), result);
    }
}
