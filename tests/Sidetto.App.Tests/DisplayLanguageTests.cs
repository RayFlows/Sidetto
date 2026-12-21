/*
 * 文件职责：核对安装、升级、手动选语言以及双语资源。使用临时注册表路径，不读取实际用户设置。
 */
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class DisplayLanguageTests
{
    /// <summary>已知的桌面版本换成英文名称，特殊版本和服务器保留原名。</summary>
    [TestMethod]
    [DataRow("Windows 11 专业版", 48, "Windows 11 Pro")]
    [DataRow("Windows 10 家庭版", 101, "Windows 10 Home")]
    [DataRow("Windows 11 Enterprise LTSC", 125, "Windows 11 Enterprise LTSC")]
    [DataRow("Windows Server 2022", 4, "Windows Server 2022")]
    public void PreservesUnrecognizedEditions(string caption, int sku, string expected) =>
        Assert.AreEqual(expected, WindowsEdition.EnglishCaption(caption, (uint)sku));

    /// <summary>用户选择具体语言后，系统显示语言不影响应用。</summary>
    [TestMethod]
    [DataRow("zh-CN", "zh-CN")]
    [DataRow("zh-TW", "zh-CN")]
    [DataRow("zh-HK", "zh-CN")]
    [DataRow("en-GB", "en-US")]
    [DataRow("de-DE", "en-US")]
    public void FollowsWindowsOnlyForAutomaticChoice(string windows, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(windows);
        Assert.AreEqual(expected, DisplayLanguage.Resolve(DisplayLanguage.SystemDefault, culture));
        Assert.AreEqual("en-US", DisplayLanguage.Resolve("en-US", culture));
        Assert.AreEqual("zh-CN", DisplayLanguage.Resolve("zh-CN", culture));
    }

    /// <summary>分别检查首次启动、从旧版升级以及再次打开时的选择。</summary>
    [TestMethod]
    [DataRow("new")]
    [DataRow("SideStage")]
    [DataRow("Sidetto")]
    public void KeepsChoiceWhenSettingsMigrate(string version)
    {
        string root = $@"Software\Sidetto.Tests\{Guid.NewGuid():N}";
        string current = root + @"\Sidetto", old = root + @"\SideStage";
        try
        {
            if (version != "new")
            {
                using var previous = Registry.CurrentUser.CreateSubKey(root + "\\" + version);
                previous.SetValue("PreviewMuted", 1);
            }
            string expected = version == "new" ? "system" : "zh-CN";
            Assert.AreEqual(expected, DisplayLanguage.Read(current, old, initialize: true));
            using (var key = Registry.CurrentUser.CreateSubKey(current)) key.SetValue("WatchMode", 1);
            Assert.AreEqual(expected, DisplayLanguage.Read(current, old));
            Assert.IsTrue(DisplayLanguage.Save(current, "en-US"));
            UserDataMigration.MigrateSettings(old, current);
            Assert.IsFalse(DisplayLanguage.Save(current, "invalid"));
            Assert.AreEqual("en-US", DisplayLanguage.Read(current, old, initialize: true));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }

    /// <summary>安装向导只决定新用户的初始语言，更新、修复和卸载重装均保留应用内的选择。</summary>
    [TestMethod]
    [DataRow("en", "en-US")]
    [DataRow("zhcn", "zh-CN")]
    [DataRow("unknown", "system")]
    public void KeepsLanguageAcrossSetupRuns(string wizard, string expected)
    {
        string root = $@"Software\Sidetto.Tests\{Guid.NewGuid():N}";
        string current = root + @"\Sidetto", legacy = root + @"\SideStage", setup = root + @"\Install";
        try
        {
            using (var record = Registry.CurrentUser.CreateSubKey(setup)) record.SetValue("SidettoInitialLanguage", wizard);
            Assert.AreEqual(expected, DisplayLanguage.Read(current, legacy, registration: setup));
            Assert.AreEqual(expected, DisplayLanguage.Read(current, legacy, initialize: true, registration: setup));
            Registry.CurrentUser.DeleteSubKey(setup);
            Assert.AreEqual(expected, DisplayLanguage.Read(current, legacy, registration: setup));
            using (var record = Registry.CurrentUser.CreateSubKey(setup)) record.SetValue("SidettoInitialLanguage", "en");
            foreach (var choice in new[] { "zh-CN", "system", "en-US" })
            {
                Assert.IsTrue(DisplayLanguage.Save(current, choice));
                Assert.AreEqual(choice, DisplayLanguage.Read(current, legacy, initialize: true, registration: setup));
            }
            Registry.CurrentUser.DeleteSubKey(current);
            using (var old = Registry.CurrentUser.CreateSubKey(legacy)) old.SetValue("WatchMode", 1);
            Assert.AreEqual("zh-CN", DisplayLanguage.Read(current, legacy, registration: setup));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }

    /// <summary>直接检查编译后的卫星程序集，禁用父文化回退，避免缺少英文时误用中文通过测试。</summary>
    [TestMethod]
    public void ResourcesHaveMatchingKeysAndArguments()
    {
        static Dictionary<string, string> Read(CultureInfo culture)
        {
            var set = UiText.ResourceManager.GetResourceSet(culture, true, false);
            Assert.IsNotNull(set, culture.Name);
            return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        }
        static string Indexes(string value) => string.Join(",", Regex.Matches(value, @"\{(\d+)")
            .Select(m => m.Groups[1].Value).Distinct().Order());
        var source = Read(CultureInfo.InvariantCulture);
        var english = Read(CultureInfo.GetCultureInfo("en"));
        CollectionAssert.AreEquivalent(source.Keys.ToArray(), english.Keys.ToArray());
        foreach (var (key, text) in source)
        {
            string translated = english[key];
            Assert.IsFalse(string.IsNullOrWhiteSpace(translated), key);
            Assert.AreEqual(CompositeFormat.Parse(text).MinimumArgumentCount,
                CompositeFormat.Parse(translated).MinimumArgumentCount, key);
            Assert.AreEqual(Indexes(text), Indexes(translated), key);
            if (key != nameof(UiText.Language)) Assert.IsFalse(Regex.IsMatch(translated, @"[\u4e00-\u9fff]"), key);
        }
    }

    /// <summary>中英文正文配对时分别显示对应语言，单语和空段保留原文。</summary>
    [TestMethod]
    [DataRow("zh-CN", "断开连接", "更新", "正文")]
    [DataRow("en-US", "Disconnect", "Update", "Details")]
    public void LoadsDesktopAndProjectText(string culture, string disconnect, string title, string body)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.AreEqual(disconnect, UiText.Disconnect);
            Assert.AreEqual((title, body), LocalizedNotes.Notice("更新", "正文\r\n\r\nEnglish\r\n\r\nUpdate\r\nDetails"));
            Assert.AreEqual(body, LocalizedNotes.ForDisplay("正文\n\n## English\nDetails"));
            Assert.AreEqual("原文", LocalizedNotes.ForDisplay("原文"));
            Assert.AreEqual("原文\n## English\n", LocalizedNotes.ForDisplay("原文\n## English\n"));
            Assert.AreEqual("Details", LocalizedNotes.Notice("Update", "Details").Body);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
