// 文件职责：在未显示的 WinForms 控件树里检查中英文布局及账户交互，不打开桌面窗口或调用登录接口。
using System.Globalization;
using Sidetto.Windows.Platform.Windows;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class AccountLayoutTests
{
    /// <summary>只遍历当前控件树，不查询桌面窗口。</summary>
    private static IEnumerable<Control> All(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => All(child).Prepend(child));

    /// <summary>可选保存无密码的离屏图，便于核对卡片和文字。</summary>
    private static void Render(Control panel, string name)
    {
        using Bitmap image = new(panel.Width, panel.Height);
        panel.DrawToBitmap(image, panel.ClientRectangle);
        if (Environment.GetEnvironmentVariable("SIDETTO_LAYOUT_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            image.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    [STATestMethod]
    [DataRow("zh-CN", 100)]
    [DataRow("zh-CN", 125)]
    [DataRow("zh-CN", 150)]
    [DataRow("en-US", 100)]
    [DataRow("en-US", 125)]
    [DataRow("en-US", 150)]
    public void EmptyDraftThenEditAndCancel(string language, int scale)
    {
        using var culture = new Language(language);
        using var font = TheatreTypography.Create(11f * scale / 100);
        using var small = TheatreTypography.Create(9f * scale / 100);
        using var title = TheatreTypography.Create(11f * scale / 100, FontStyle.Bold);
        using var symbols = new Font("Segoe MDL2 Assets", 12f * scale / 100);
        var state = new SessionAccounts(new FakeAccounts());
        using var panel = new Panel { Size = new(320 * scale / 100, 660 * scale / 100), BackColor = SettingsPlacement.WingPaper };
        TextBox? password = null;
        bool confirmed = false;
        using var editor = new AccountEditor(font, small, title, symbols, null, null, state.NameError,
            (summary, action) =>
            {
                Assert.AreNotEqual('\0', password!.PasswordChar);
                StringAssert.Contains(summary, "Sidetto-Standard");
                StringAssert.Contains(summary, UiText.StandardGrant);
                confirmed = true;
                return false;
            }, (_, _, _) => Assert.Fail("Canceled"));
        panel.Controls.Add(editor);
        panel.CreateControl();
        var items = All(panel).ToArray();
        var name = items.OfType<TextBox>().Single(x => x.AccessibleName == UiText.LocalAccountName);
        password = items.OfType<TextBox>().Single(x => x.AccessibleName == UiText.AccountPassword);
        var roles = items.OfType<AccountChoice>().OrderBy(x => x.Top).ToArray();
        var submit = items.OfType<Button>().Single(x => x.Text == UiText.ConfirmOwn);
        var save = items.OfType<SettingsSwitch>().Single();
        Assert.IsTrue(save.Checked);
        Assert.AreEqual("Sidetto", name.Text);
        Assert.AreEqual(0, password.TextLength);
        Assert.AreEqual(UiText.NewSecret, password.PlaceholderText);
        Assert.AreEqual(UiText.Administrator, roles[0].Text);
        Assert.IsFalse(submit.Enabled);
        roles[0].PerformClick();
        Assert.AreEqual("Sidetto-Admin", name.Text);
        Assert.IsTrue(password.Width > 160);
        Assert.IsTrue(roles[0].Bottom <= roles[1].Top && roles[1].Bottom <= submit.Top);
        Render(panel, $"create-{language}-{scale}");
        name.Text = "Custom";
        password.Text = Guid.NewGuid().ToString("N");
        roles[1].PerformClick();
        save.Checked = false;
        Assert.AreEqual("Custom", name.Text);
        Assert.AreEqual(32, password.TextLength);
        name.Text = "Taken";
        Assert.IsFalse(submit.Enabled);
        items.OfType<Button>().Single(x => x.AccessibleName == UiText.LocalNameReset).PerformClick();
        Assert.AreEqual("Sidetto-Standard", name.Text);
        items.OfType<PasswordVisibilityButton>().Single().PerformClick();
        Assert.AreEqual('\0', password.PasswordChar);
        submit.PerformClick();
        Assert.IsTrue(confirmed);
        Assert.AreEqual(32, password.TextLength);
        editor.Dispose();
        Assert.AreEqual(0, password.TextLength);
    }

    [STATestMethod]
    [DataRow("zh-CN", false)]
    [DataRow("en-US", false)]
    [DataRow("zh-CN", true)]
    [DataRow("en-US", true)]
    public void MinimumHomeWithoutShowingAWindow(string language, bool disconnected)
    {
        using var culture = new Language(language);
        var local = new FakeAccounts();
        if (disconnected)
        {
            local.Registered = new("Sidetto-Standard", "other", "test");
            local.ChildSid = "other";
        }
        var vault = new AccountVault(sid => new(() => sid == null, () => throw new AssertFailedException(),
            _ => Assert.Fail(), () => Assert.Fail()));
        using var form = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "account-check"), pollSessions: false, sessionInspector: local,
            settingsKey: @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N"), requestPreviewConnection: _ => Assert.Fail(),
            readRemoteApps: () => default, localAccounts: local, vault: vault, registerDesktopKeys: false);
        Assert.IsFalse(form.IsHandleCreated);
        if (disconnected)
        {
            var switches = All(form).OfType<SettingsSwitch>();
            Assert.IsFalse(switches.Single(x => x.Text == UiText.GameMouse).Enabled);
            var clipboard = switches.Single(x => x.Text == UiText.ShareClipboard);
            Assert.IsFalse(clipboard.Enabled || clipboard.Checked);
            Assert.IsFalse(form.UuEnabled || form.ToDeskEnabled || form.ParentRecoveryEnabled || form.AssistantEnabled);
        }
        var paper = All(form).OfType<PaperSurface>().Single();
        var home = (PaperScrollPage)paper.Parent!.Parent!;
        using var panel = new Panel { Size = new Size(776, 545) };
        home.Dock = DockStyle.Fill;
        panel.Controls.Add(home);
        panel.CreateControl();
        var controls = All(home).ToArray();
        var summary = controls.OfType<Button>().Single(x => x.Text.Contains(UiText.ChecksPassed) || x.Text.Contains(UiText.ChecksReview));
        if (summary.Text.EndsWith('⌃')) summary.PerformClick();
        panel.PerformLayout();
        var cards = controls.OfType<AccountChoice>().Where(x => x.Visible).OrderBy(x => x.Top).ToArray();
        var connect = controls.OfType<Button>().Single(x => x.Text == (disconnected ? UiText.Reconnect : UiText.Connect));
        Render(panel, $"home-{language}-{disconnected}");
        Assert.HasCount(disconnected ? 1 : 2, cards);
        Assert.IsTrue(cards[0].Width > 250, cards[0].Bounds.ToString());
        StringAssert.Contains(cards[0].Text, disconnected ? "Sidetto-Standard" : "Lin");
        Assert.IsTrue(cards[^1].Bottom <= connect.Parent!.Top);
        Assert.IsFalse(form.IsHandleCreated);
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void BlankPreservesSavedAndOnceDoesNotOverwrite(string language)
    {
        using var culture = new Language(language);
        using var font = TheatreTypography.Create(11);
        using var small = TheatreTypography.Create(9);
        using var panel = new Panel { Size = new Size(305, 425), BackColor = SettingsPlacement.WingPaper };
        int kept = 0, deleted = 0, saved = 0, used = 0;
        var account = new LoginAccount("Sidetto-Admin", "second", "test");
        using var editor = new InlineCredentialEditor(font, small, true, new(_ => Task.CompletedTask),
            _ => saved++, () => deleted++, account, true, () => kept++, c =>
            {
                Assert.AreEqual(account.Name, c.UserName);
                Assert.AreEqual(account.Domain, c.Domain);
                used++;
            });
        panel.Controls.Add(editor);
        panel.CreateControl();
        var items = All(panel).ToArray();
        var password = items.OfType<TextBox>().Single(x => x.AccessibleName == UiText.AccountPassword);
        var eye = items.OfType<PasswordVisibilityButton>().Single();
        var submit = items.OfType<Button>().Single(x => x.Text == UiText.SaveCredentials);
        var remember = items.OfType<SettingsSwitch>().Single(x => x.Text == UiText.StoreHere);
        Assert.AreEqual(0, password.TextLength);
        Assert.AreEqual(UiText.SameSecret, password.PlaceholderText);
        eye.PerformClick();
        Assert.AreEqual(0, password.TextLength);
        submit.PerformClick();
        Assert.AreEqual(1, kept);
        remember.Checked = false;
        Assert.IsFalse(submit.Enabled);
        password.Text = Guid.NewGuid().ToString("N");
        submit.PerformClick();
        Assert.AreEqual(1, used);
        Assert.AreEqual(0, saved + deleted + password.TextLength);
        var remove = items.OfType<Button>().Single(x => x.Text == UiText.DeleteSavedCredentials);
        remove.PerformClick();
        items.OfType<Button>().Single(x => x.Text == UiText.Cancel).PerformClick();
        Assert.AreEqual(0, deleted);
        remove.PerformClick();
        items.OfType<Button>().Single(x => x.Text == UiText.ConfirmRemove).PerformClick();
        Assert.AreEqual(1, deleted);
        Assert.IsTrue(items.OfType<TextBox>().Any(x => x.Text == account.Name && x.ReadOnly));
    }

    private sealed class Language : IDisposable
    {
        private readonly CultureInfo _original = CultureInfo.CurrentUICulture;
        internal Language(string language) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        public void Dispose() => CultureInfo.CurrentUICulture = _original;
    }
}
