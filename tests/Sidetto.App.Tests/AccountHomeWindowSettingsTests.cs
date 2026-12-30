// 文件职责：离屏操作通用设置并回读隔离偏好，不关闭真实窗口或执行会话命令。
using Microsoft.Win32;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>重开时在第一次打开设置之前就应用装扮；小窗口的观看按钮不能压出卡片。</summary>
    [STATestMethod]
    public void SavedHomeThemeAppliesOnTheFirstPage()
    {
        Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root);
        var tile = All(root).OfType<SessionTile>().Single();
        Assert.IsTrue(tile.Watch.Visible && tile.ClientRectangle.Contains(tile.Watch.Bounds));
        Assert.IsGreaterThan(0, tile.Watch.Padding.Left, "观看图标需要在文字前留位");
        Capture(root, "parchment-small");
        Button(root, UiText.HomeGeneral).PerformClick();
        var selected = All(root).OfType<HomeThemeOption>().Single(x => x.Checked);
        Assert.AreEqual(HomeTheme.Parchment, selected.Theme);
        Assert.AreEqual(UiText.HomeThemeParchment, selected.Text);
        Assert.IsEmpty(_requests);
    }

    /// <summary>首页装扮和设置按钮样式分别保存。来回切换时保留账户，观看入口仍在壁纸内。</summary>
    [STATestMethod]
    public void HomeThemeSwitchKeepsAccountAndDesktopActions()
    {
        using var root = new Panel { Size = new(1100, 696) };
        _local.Accounts.Add(new("Sidetto", "standard", "test"));
        using var form = Create(root);
        var tile = All(root).OfType<SessionTile>().Single();
        var original = tile.Watch.Bounds;
        Button(root, "Sidetto-Admin").PerformClick();
        Button(root, UiText.HomeGeneral).PerformClick();
        var themes = All(root).OfType<HomeThemeOption>().ToArray();
        var styles = All(root).OfType<SettingsStyleOption>().ToArray();
        void CheckSelection(HomeTheme theme, SettingsEntryStyle style)
        {
            var saved = new PreviewPreferences(_key);
            Assert.AreEqual(theme, themes.Single(x => x.Visible && x.Checked).Theme);
            Assert.AreEqual(style, styles.Single(x => x.Visible && x.Checked).Style);
            Assert.AreEqual(theme, saved.Theme);
            Assert.AreEqual(style, saved.EntryStyle);
        }
        CollectionAssert.AreEqual(
            new[] { SettingsEntryStyle.Standard, SettingsEntryStyle.Brass, SettingsEntryStyle.Paperclip },
            styles.OrderBy(x => x.Left).Select(x => x.Style).ToArray());
        CheckSelection(HomeTheme.Default, SettingsEntryStyle.Standard);
        Capture(root, "appearance-default");
        themes.Single(x => x.Theme == HomeTheme.Parchment).PerformClick();
        CheckSelection(HomeTheme.Parchment, SettingsEntryStyle.Standard);
        styles.Single(x => x.Style == SettingsEntryStyle.Paperclip).PerformClick();
        CheckSelection(HomeTheme.Parchment, SettingsEntryStyle.Paperclip);
        Assert.AreEqual("admin", _local.SelectedSid);
        Capture(root, "parchment-general");
        Button(root, "Sidetto-Admin").PerformClick();
        Assert.AreSame(tile, All(root).OfType<SessionTile>().Single());
        Assert.AreNotEqual(original, tile.Watch.Bounds);
        Assert.IsTrue(tile.Watch.Visible && tile.ClientRectangle.Contains(tile.Watch.Bounds));
        int D(int n) => tile.LogicalToDeviceUnits(n);
        int WidthOf(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        Assert.IsGreaterThanOrEqualTo(WidthOf(tile.Text, tile.Watch.Font) + D(68), tile.Watch.Left);
        Assert.IsGreaterThanOrEqualTo(WidthOf(tile.Watch.Text, tile.Watch.Font) + D(40), tile.Watch.Width);
        Capture(root, "parchment-admin");
        Button(root, UiText.DesktopAccount).PerformClick();
        Capture(root, "parchment-desktop");
        Button(root, UiText.HomeSettings).PerformClick();
        Capture(root, "parchment-options");
        Button(root, UiText.HomeGeneral).PerformClick();
        themes.Single(x => x.Theme == HomeTheme.Default).PerformClick();
        CheckSelection(HomeTheme.Default, SettingsEntryStyle.Paperclip);
        styles.Single(x => x.Style == SettingsEntryStyle.Brass).PerformClick();
        CheckSelection(HomeTheme.Default, SettingsEntryStyle.Brass);
        Button(root, UiText.DesktopAccount).PerformClick();
        Assert.AreEqual(original, tile.Watch.Bounds);
        Assert.IsEmpty(_requests);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>损坏值回退每次询问。弹窗与设置双向同步；只有确认过的自动注销才会持久化。</summary>
    [STATestMethod]
    public void SessionWindowPreferenceIsSharedAndReversible()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_key)) key.SetValue("SessionWindowClose", 99);
        using var root = new Panel { Size = new(926, 646) };
        using var home = Create(root);
        Button(root, UiText.HomeGeneral).PerformClick();
        var selector = All(root).OfType<PaperComboBox>().Single(x => x.AccessibleName == UiText.SessionCloseSetting);
        Assert.IsTrue(selector.Visible);
        Assert.AreEqual(UiText.SessionAsk, selector.ConfirmedItem);
        selector.SelectedIndex = (int)SessionWindowAction.Disconnect;
        Assert.AreEqual(SessionWindowAction.Disconnect, new PreviewPreferences(_key).OnSessionWindowClose);
        _answers.AddRange([DialogResult.Cancel, DialogResult.OK]);
        selector.SelectedIndex = (int)SessionWindowAction.SignOut;
        Assert.AreEqual(UiText.Disconnect, selector.ConfirmedItem);
        Assert.AreEqual(SessionWindowAction.Disconnect, new PreviewPreferences(_key).OnSessionWindowClose);
        selector.SelectedIndex = (int)SessionWindowAction.SignOut;
        Assert.AreEqual(SessionWindowAction.SignOut, new PreviewPreferences(_key).OnSessionWindowClose);
        typeof(ParchmentPreviewForm).GetMethod("RememberSessionClose", Private)!.Invoke(home, [SessionWindowAction.Hide]);
        Assert.AreEqual(UiText.SessionHide, selector.ConfirmedItem);
        selector.SelectedIndex = (int)SessionWindowAction.Ask;
        Assert.AreEqual(SessionWindowAction.Ask, new PreviewPreferences(_key).OnSessionWindowClose);
        Assert.AreEqual(2, _dialogs);
        Assert.IsEmpty(_requests);
        Assert.IsFalse(home.IsHandleCreated);
    }
}
