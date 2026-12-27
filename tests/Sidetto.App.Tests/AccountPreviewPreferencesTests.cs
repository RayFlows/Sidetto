/*
 * 文件职责：在隔离注册表中验证通用默认值、各账户快照与旧版升级的关系。
 * 不读取 Windows 凭据，不创建账户、会话、计划任务，也不访问真实用户配置。
 */
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountPreviewPreferencesTests
{
    private readonly string _key = @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N");
    private AccountPreviewPreferences Store => new(_key);

    /// <summary>本测试只创建一个随机键，无论成功或失败都清除该键。</summary>
    [TestCleanup]
    public void CleanUp() => Registry.CurrentUser.DeleteSubKey(_key, false);

    /// <summary>另一个窗口正在写入时，界面仍可读取已提交值，写入返回失败，稍后可重试。</summary>
    [STATestMethod]
    public void BusyWriterDoesNotBlockUiOrLoseCommittedValues()
    {
        var store = Store;
        store.Initialize("desktop", []);
        var original = store.ForAccount("desktop").Profile;
        using var locked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            using var mutex = new Mutex(false, store.MutexName);
            mutex.WaitOne();
            try { locked.Set(); release.Wait(TimeSpan.FromSeconds(8)); }
            finally { mutex.ReleaseMutex(); }
        });
        var previous = SynchronizationContext.Current;
        using var ui = new WindowsFormsSynchronizationContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            Assert.IsTrue(locked.Wait(TimeSpan.FromSeconds(5)));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            store.Initialize("desktop", []);
            var account = store.ForAccount("desktop");
            Assert.AreEqual(original, account.Profile);
            Assert.IsFalse(account.SaveClipboard(!original.ShareClipboard));
            Assert.AreEqual(original, account.Profile);
            Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(2));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            release.Set();
            writer.GetAwaiter().GetResult();
        }
        Assert.IsTrue(store.ForAccount("desktop").SaveClipboard(!original.ShareClipboard));
        Assert.AreEqual(!original.ShareClipboard, store.ForAccount("desktop").ShareClipboard);
    }

    /// <summary>旧版共用画面和声音迁入每个已有账户，原来的独立输入选择也保留。</summary>
    [TestMethod]
    public void UpgradeKeepsEachExistingAccountsEffectiveSettings()
    {
        var legacy = new PreviewPreferences(_key);
        Assert.IsTrue(legacy.SaveDisplay(new(new(1728, 972), PreviewScalingMode.OneToOne, false), true));
        Assert.IsTrue(legacy.SaveMuted(false));
        Assert.IsTrue(legacy.SaveGameMouse(true));
        Assert.IsTrue(legacy.SaveOpenSettingsKey(Keys.F9));
        using var key = Registry.CurrentUser.CreateSubKey(_key);
        key.SetValue("ShareClipboard.standard", 1);
        key.SetValue("NativeMouse.standard", 1);
        var store = Store;
        store.Initialize("desktop", ["admin", "standard"]);
        var desktop = store.ForAccount("desktop");
        var admin = store.ForAccount("admin");
        var standard = store.ForAccount("standard");
        foreach (var account in new[] { desktop, admin, standard })
        {
            Assert.AreEqual(legacy.Display, account.Display);
            Assert.IsTrue(account.CustomResolution);
            Assert.AreEqual(new RemoteDesktopResolution(1728, 972), account.LastCustomResolution);
            Assert.IsFalse(account.Muted);
        }
        Assert.IsTrue(desktop.ShareClipboard && desktop.GameMouse);
        Assert.IsFalse(admin.ShareClipboard || admin.GameMouse);
        Assert.IsTrue(standard.ShareClipboard && standard.GameMouse);
        Assert.AreEqual(Keys.F9, new PreviewPreferences(_key).OpenSettingsKey);
        Assert.IsTrue(new PreviewPreferences(_key).GameMouse);
    }

    /// <summary>新装时主桌面默认共享剪贴板，升级时还可能启用了游戏鼠标；两者都不能默认带给新账户。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NewIndependentAccountDoesNotInheritDesktopInput(bool upgrade)
    {
        var desktop = new PreviewPreferences(_key);
        if (upgrade)
        {
            Assert.IsTrue(desktop.SaveClipboard(true));
            Assert.IsTrue(desktop.SaveGameMouse(true));
            Assert.IsTrue(desktop.SaveMuted(false));
            Assert.IsTrue(desktop.SaveDisplay(new(new(1728, 972), PreviewScalingMode.OneToOne, false), true));
        }
        var original = ConnectionProfile.From(desktop);
        var expected = original with { ShareClipboard = false, GameMouse = false };
        Store.Initialize("desktop", []);
        Assert.AreEqual(original, Store.ForAccount("desktop").Profile);
        Assert.AreEqual(expected, Store.ReadDefaults());
        Assert.AreEqual(expected, Store.ForAccount("new").Profile);

        // 旧设置以后再变，已经迁移的主桌面和通用默认值都不跟着变。
        Assert.IsTrue(desktop.SaveClipboard(false));
        Assert.IsTrue(desktop.SaveMuted(!desktop.Muted));
        Store.Initialize("desktop", ["new"]);
        Assert.AreEqual(original, Store.ForAccount("desktop").Profile);
        Assert.AreEqual(expected, Store.ForAccount("later").Profile);
    }

    /// <summary>旧 SID 按功能独立迁移。通用设置显式开启后仅影响后来创建和主动恢复的账户。</summary>
    [TestMethod]
    public void ExplicitDefaultsAndOldSidChoicesSurviveReopening()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key);
        key.SetValue("ShareClipboard.old", 1);
        key.SetValue("NativeMouse.old", 0);
        Store.Initialize("desktop", ["old"]);
        var defaults = Store.EditDefaults();
        Assert.IsTrue(defaults.SaveGameMouse(true));
        var first = Store.ForAccount("first");
        Assert.IsFalse(first.ShareClipboard);
        Assert.IsTrue(first.GameMouse);
        Assert.IsTrue(defaults.SaveClipboard(true));
        key.SetValue("ShareClipboard.old", 0);
        key.SetValue("NativeMouse.old", 1);
        Store.Initialize("desktop", ["old", "first"]);
        Assert.IsTrue(Store.ForAccount("old").ShareClipboard);
        Assert.IsFalse(Store.ForAccount("old").GameMouse);
        Assert.AreEqual(first.Profile, Store.ForAccount("first").Profile);
        var next = Store.ForAccount("next");
        Assert.IsTrue(next.ShareClipboard && next.GameMouse);
        Assert.IsTrue(Store.RestoreDefaults("first"));
        Assert.AreEqual(next.Profile, Store.ForAccount("first").Profile);
        Assert.IsFalse(Store.ForAccount("old").GameMouse);
    }

    /// <summary>默认值只影响后来创建的身份，已有主桌面、管理员和标准账户各自保留选择。</summary>
    [TestMethod]
    public void NewAccountsCopyDefaultsOnceAndExistingAccountsStayIndependent()
    {
        var store = Store;
        store.Initialize("desktop", ["admin"]);
        var defaults = store.ReadDefaults() with { Width = 1280, Height = 720, Muted = false, ShareClipboard = false };
        Assert.IsTrue(store.SaveDefaults(defaults));
        var standard = store.ForAccount("standard");
        Assert.AreEqual(defaults, standard.Profile);
        Assert.AreEqual(1920, store.ForAccount("desktop").Display.Resolution.Width);
        Assert.IsTrue(standard.SaveDisplay(new(new(1600, 900)), false));
        Assert.IsTrue(store.ForAccount("admin").SaveMuted(false));
        Assert.IsTrue(store.SaveDefaults(defaults with { Width = 2560, Height = 1440 }));
        var reopened = Store;
        reopened.Initialize("desktop", ["admin", "standard"]);
        Assert.AreEqual(1600, reopened.ForAccount("standard").Display.Resolution.Width);
        Assert.IsFalse(reopened.ForAccount("admin").Muted);
        Assert.IsTrue(reopened.ForAccount("desktop").Muted);
        Assert.AreEqual(2560, reopened.ForAccount("later").Display.Resolution.Width);
        Assert.AreEqual(1920, new PreviewPreferences(_key).Display.Resolution.Width);
    }

    /// <summary>重新打开和切换账户都按 SID 定位，账户显示名称和类型不参与索引。</summary>
    [TestMethod]
    public void ReopeningAndSwitchingKeepsResolutionHistoryAndInputChoices()
    {
        Store.Initialize("desktop", ["first", "second"]);
        var first = Store.ForAccount("first");
        Assert.IsTrue(first.SaveDisplay(new(new(1500, 900)), true));
        Assert.IsTrue(first.SaveDisplay(new(new(1280, 720)), false));
        Assert.IsTrue(first.SaveMuted(false));
        Assert.IsTrue(first.SaveClipboard(true));
        Assert.IsTrue(first.SaveGameMouse(true));
        var other = Store.ForAccount("second");
        Assert.IsTrue(other.Muted);
        Assert.IsFalse(other.ShareClipboard || other.GameMouse);
        var restored = Store.ForAccount("first");
        Assert.AreEqual(new RemoteDesktopResolution(1280, 720), restored.Display.Resolution);
        Assert.AreEqual(new RemoteDesktopResolution(1500, 900), restored.LastCustomResolution);
        Assert.IsFalse(restored.CustomResolution || restored.Muted);
        Assert.IsTrue(restored.ShareClipboard && restored.GameMouse);
    }

    /// <summary>旧窗口修改比例或声音时，不能覆盖另一窗口刚保存的分辨率和自定义历史。</summary>
    [TestMethod]
    public void StaleWindowMergesOnlyItsChangedFields()
    {
        Store.Initialize("desktop", []);
        var first = Store.ForAccount("desktop");
        var stale = Store.ForAccount("desktop");
        Assert.IsTrue(first.SaveDisplay(new(new(1500, 900)), true));
        Assert.IsTrue(stale.SaveDisplay(new(stale.Display.Resolution, preserveAspectRatio: false), false));
        Assert.IsTrue(first.SaveMuted(false));
        var current = Store.ForAccount("desktop");
        Assert.AreEqual(new RemoteDesktopResolution(1500, 900), current.Display.Resolution);
        Assert.IsTrue(current.CustomResolution);
        Assert.AreEqual(current.Display.Resolution, current.LastCustomResolution);
        Assert.IsFalse(current.Display.PreserveAspectRatio || current.Muted);
    }

    /// <summary>通用设置页也按字段保存，不让旧页面的声音修改覆盖另一个窗口刚保存的分辨率。</summary>
    [TestMethod]
    public void DefaultEditorsMergeWithoutChangingExistingAccounts()
    {
        Store.Initialize("desktop", []);
        var first = Store.EditDefaults();
        var second = Store.EditDefaults();
        Assert.IsTrue(first.SaveDisplay(new(new(1500, 900)), true));
        Assert.IsTrue(second.SaveMuted(false));
        Assert.AreEqual(1500, Store.ReadDefaults().Width);
        Assert.IsFalse(Store.ReadDefaults().Muted);
        Assert.AreEqual(1920, Store.ForAccount("desktop").Display.Resolution.Width);
        Assert.IsTrue(Store.ForAccount("desktop").Muted);
    }

    /// <summary>同时写入不同账户和不同字段时，读改写交接不能丢掉任何一方。</summary>
    [TestMethod]
    public void ConcurrentWritesPreserveBothAccountsAndUnrelatedOptions()
    {
        Store.Initialize("desktop", ["admin"]);
        Parallel.For(0, 20, i =>
        {
            var account = Store.ForAccount(i % 2 == 0 ? "desktop" : "admin");
            Assert.IsTrue(i % 4 < 2 ? account.SaveMuted(false) : account.SaveGameMouse(true));
        });
        foreach (string sid in new[] { "desktop", "admin" })
        {
            var account = Store.ForAccount(sid);
            Assert.IsFalse(account.Muted);
            Assert.IsTrue(account.GameMouse);
        }
    }

    /// <summary>恢复只替换指定账户的连接选择，旧版全局快捷键和另一账户不变。</summary>
    [TestMethod]
    public void ExplicitRestoreAndDeletionAreLimitedToOneSid()
    {
        Store.Initialize("desktop", ["admin", "standard"]);
        var legacy = new PreviewPreferences(_key);
        Assert.IsTrue(legacy.SaveOpenSettingsKey(Keys.F8));
        Assert.IsTrue(legacy.SaveWatchModeKey(Keys.F9));
        Assert.IsTrue(legacy.SaveGameMouseKey(Keys.F10));
        using var oldKey = Registry.CurrentUser.CreateSubKey(_key);
        oldKey.SetValue("WatchMode", 1);
        Assert.IsTrue(legacy.SuppressReminder(mousePause: false));
        var desktop = Store.ForAccount("desktop").Profile;
        Assert.IsTrue(Store.ForAccount("standard").SaveMuted(false));
        var defaults = Store.ReadDefaults() with { Width = 1280, Height = 800, GameMouse = true };
        Assert.IsTrue(Store.SaveDefaults(defaults));
        Assert.IsTrue(Store.RestoreDefaults("admin"));
        Assert.AreEqual(defaults, Store.ForAccount("admin").Profile);
        Assert.IsFalse(Store.ForAccount("standard").Muted);
        Assert.AreEqual(desktop, Store.ForAccount("desktop").Profile);
        var global = new PreviewPreferences(_key);
        Assert.AreEqual((Keys.F8, Keys.F9, Keys.F10), (global.OpenSettingsKey, global.WatchModeKey, global.GameMouseKey));
        Assert.AreEqual(1, oldKey.GetValue("WatchMode"));
        Assert.IsTrue(global.HideWatchClickReminder);
        Assert.IsTrue(Store.RemoveAccount("standard"));
        Assert.AreEqual(defaults, Store.ForAccount("new-standard-sid").Profile);
        Store.Initialize("desktop", ["admin"]);
        Assert.AreEqual(defaults, Store.ForAccount("admin").Profile);
    }

    /// <summary>尺寸和缩放损坏时只回退这些字段，原声音和剪贴板选择继续保留。</summary>
    [TestMethod]
    public void InvalidDisplayKeepsSavedAudioAndClipboard()
    {
        Store.Initialize("desktop", []);
        Assert.IsTrue(Store.ForAccount("desktop").SaveMuted(false));
        Assert.IsTrue(Store.ForAccount("desktop").SaveClipboard(false));
        using var key = Registry.CurrentUser.OpenSubKey(_key, true)!;
        var document = JsonNode.Parse((string)key.GetValue(AccountPreviewPreferences.ValueName)!)!;
        var account = document["Accounts"]!["desktop"]!;
        account["Width"] = 99999;
        account["ScalingMode"] = 77;
        key.SetValue(AccountPreviewPreferences.ValueName, document.ToJsonString());
        var loaded = Store.ForAccount("desktop");
        Assert.AreEqual(ChildSessionPreviewSettings.Default, loaded.Display);
        Assert.IsFalse(loaded.Muted || loaded.ShareClipboard);
    }

    /// <summary>无法解析或来自未来版本的资料保留原文，保存不能静默覆盖它。</summary>
    [TestMethod]
    [DataRow("broken")]
    [DataRow("{\"Version\":2}")]
    [DataRow("{\"Version\":1,\"Defaults\":null,\"Accounts\":{}}")]
    public void UnreadableDocumentIsPreserved(string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key);
        key.SetValue(AccountPreviewPreferences.ValueName, value);
        Assert.Throws<IOException>(() => Store.Initialize("desktop", []));
        Assert.IsFalse(Store.SaveDefaults(new()));
        Assert.AreEqual(value, key.GetValue(AccountPreviewPreferences.ValueName));
        var temporary = new AccountConnectionPreferences(new(), null);
        Assert.IsFalse(temporary.SaveMuted(false));
        Assert.IsNull(key.GetValue("PreviewMuted"));
    }
}
