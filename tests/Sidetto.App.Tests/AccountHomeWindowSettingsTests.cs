// 文件职责：离屏操作通用设置并回读隔离偏好，不关闭真实窗口或执行会话命令。
using Microsoft.Win32;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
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
