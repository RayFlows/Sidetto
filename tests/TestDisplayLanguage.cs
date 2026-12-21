/*
 * 文件职责：在测试进程里指定界面语言，方便同一台电脑分别验收中文和英文。
 */
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sidetto.Tests;

/// <summary>由桌面程序和子会话库的测试共用。</summary>
[TestClass]
public sealed class TestDisplayLanguage
{
    /// <summary>默认沿用系统给测试进程的语言。指定语言时不写注册表，保留本机日期和数字格式。</summary>
    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        string? language = Environment.GetEnvironmentVariable("SIDETTO_TEST_LANGUAGE");
        if (string.IsNullOrEmpty(language)) return;
        if (language is not ("zh-CN" or "en-US")) throw new ArgumentException(nameof(language));
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo(language);
        context.WriteLine($"本次测试的界面语言为 {language}。");
    }

    /// <summary>确认测试线程能按指定语言读取编译后的文字。</summary>
    [TestMethod]
    public void MatchesRequestedLanguage()
    {
        string? language = Environment.GetEnvironmentVariable("SIDETTO_TEST_LANGUAGE");
        if (!string.IsNullOrEmpty(language))
            Assert.AreEqual(language == "en-US" ? "Disconnect" : "断开连接", UiText.Disconnect);
    }
}
