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
        int queries = 0;
        var state = new SessionAccounts(new FakeAccounts());
        using var panel = new Panel { Size = new(320 * scale / 100, 660 * scale / 100), BackColor = SettingsPlacement.WingPaper };
        TextBox? password = null;
        bool confirmed = false;
        using var editor = new AccountEditor(font, small, title, symbols, null, null, value => { queries++; return state.NameError(value); },
            (summary, action) =>
            {
                Assert.AreNotEqual('\0', password!.PasswordChar);
                StringAssert.Contains(summary, "Sidetto-Standard");
                StringAssert.Contains(summary, UiText.StandardGrant);
                confirmed = true;
                return false;
            }, (_, _, _, _) => Assert.Fail("Canceled"));
        panel.Controls.Add(editor);
        panel.CreateControl();
        var items = All(panel).ToArray();
        var name = items.OfType<TextBox>().Single(x => x.AccessibleName == UiText.LocalAccountName);
        password = items.OfType<TextBox>().Single(x => x.AccessibleName == UiText.AccountPassword);
        var roles = items.OfType<AccountChoice>().OrderBy(x => x.Top).ToArray();
        var submit = items.OfType<Button>().Single(x => x.Text == UiText.ConfirmOwn);
        var save = items.OfType<SettingsSwitch>().Single(x => x.Text == UiText.StoreHere);
        var remote = items.OfType<SettingsSwitch>().Single(x => x.Text == UiText.RemoteLogon);
        Assert.IsFalse(remote.Visible || remote.Checked);
        Assert.IsTrue(save.Checked);
        var note = items.OfType<SettingsCaption>().Single(x => x.Text == UiText.StoreNote);
        Assert.AreEqual("Sidetto", name.Text);
        Assert.AreEqual(0, password.TextLength);
        Assert.AreEqual(UiText.NewSecret, password.PlaceholderText);
        Assert.AreEqual(UiText.Administrator, roles[0].Text);
        Assert.IsFalse(submit.Enabled);
        roles[0].PerformClick();
        Assert.AreEqual("Sidetto-Admin", name.Text);
        Assert.IsTrue(password.Width > 160);
        Assert.IsTrue(name.Visible && password.Visible && name.Height > 0 && password.Height > 0);
        var eye = items.OfType<PasswordVisibilityButton>().Single();
        Assert.IsTrue(password.Right <= eye.Left && eye.Right < password.Parent!.Width);
        Assert.IsTrue(name.Left > 14 && name.Top > name.Font.Height);
        Assert.IsTrue(roles[0].Bottom <= roles[1].Top && roles[1].Bottom <= submit.Top);
        Render(panel, $"create-{language}-{scale}");
        name.Text = "Custom";
        int before = queries;
        password.Text = Guid.NewGuid().ToString("N");
        Assert.AreEqual(before, queries, "Password edits must not check Windows account names");
        roles[1].PerformClick();
        Assert.IsTrue(remote.Visible);
        Assert.IsFalse(remote.Checked);
        remote.Checked = true;
        roles[0].PerformClick();
        Assert.IsFalse(remote.Visible || remote.Checked);
        roles[1].PerformClick();
        Assert.IsFalse(remote.Checked);
        StringAssert.Contains(AccountEditor.Confirmation("Test", true, false, true), UiText.RemoteLogonScope);
        Assert.IsFalse(AccountEditor.Confirmation("Test", true, true, true).Contains(UiText.RemoteLogonScope));
        save.Checked = false;
        Assert.AreEqual(UiText.NoStoreNote, note.Text);
        Assert.AreEqual("Custom", name.Text);
        Assert.AreEqual(32, password.TextLength);
        name.Text = "Taken";
        Assert.IsFalse(submit.Enabled);
        items.OfType<Button>().Single(x => x.AccessibleName == UiText.LocalNameReset).PerformClick();
        Assert.AreEqual("Sidetto-Standard", name.Text);
        eye.PerformClick();
        Assert.AreEqual('\0', password.PasswordChar);
        submit.PerformClick();
        Assert.IsTrue(confirmed);
        Assert.AreEqual(32, password.TextLength);
        editor.Dispose();
        Assert.AreEqual(0, password.TextLength);
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void ConfirmationShowsAccountAndImpactBeforeAnyAction(string language)
    {
        using var culture = new Language(language);
        foreach (bool creating in new[] { true, false })
        foreach (bool admin in new[] { true, false })
        {
            string name = admin ? "Sidetto-Admin" : "Sidetto-Standard";
            string message = AccountEditor.Confirmation(name, creating, admin);
            StringAssert.Contains(message, name);
            StringAssert.Contains(message, admin ? UiText.Administrator : UiText.StandardRole);
            using var dialog = AccountEditor.ConfirmationDialog(creating ? UiText.CreateOwn : UiText.ChangeRole,
                message, creating ? UiText.ConfirmOwn : UiText.ChangeRole);
            Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
            Assert.AreSame(dialog.CancelButton, dialog.ActiveControl as IButtonControl);
            var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
            using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
            panel.Controls.Add(grid);
            panel.CreateControl();
            panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
            Render(panel, $"confirm-{language}-{creating}-{admin}");
            Assert.IsTrue(All(panel).OfType<Label>().Any(x => x.Text == message), "Confirmation needs scrolling");
            Assert.IsFalse(dialog.IsHandleCreated);
        }
    }

    /// <summary>确认内容不滚动即可读完，初始焦点、回车和 Esc 都取消。</summary>
    [STATestMethod]
    [DataRow("zh-CN", false)]
    [DataRow("zh-CN", true)]
    [DataRow("en-US", false)]
    [DataRow("en-US", true)]
    public void DeleteDialogNamesTheAccountAndDefaultsToCancel(string language, bool admin)
    {
        using var culture = new Language(language);
        var target = new LoginAccount("Sidetto-Standard", "test-id", "LOCAL-PC");
        using var dialog = ParchmentPreviewForm.DeleteAccountDialog(target, admin);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        Assert.AreSame(dialog.CancelButton, dialog.ActiveControl as IButtonControl);
        Assert.AreEqual(DialogResult.Cancel, dialog.CancelButton!.DialogResult);
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
        panel.Controls.Add(grid);
        panel.CreateControl();
        panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
        Render(panel, $"delete-{language}-{admin}");
        var details = All(panel).OfType<Label>().Single(x => x.Text.Contains(target.Qualified));
        StringAssert.Contains(details.Text, admin ? UiText.Administrator : UiText.StandardRole);
        var delete = All(panel).OfType<Button>().Single(x => x.Text == UiText.DeleteOwnAction);
        Assert.AreEqual(DialogResult.OK, delete.DialogResult);
        Assert.IsTrue(details.Bottom <= delete.Parent!.Top);
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    [STATestMethod]
    [DataRow("zh-CN", false, false)]
    [DataRow("en-US", false, false)]
    [DataRow("zh-CN", true, false)]
    [DataRow("en-US", true, false)]
    [DataRow("zh-CN", false, true)]
    [DataRow("en-US", false, true)]
    public void MinimumHomeWithoutShowingAWindow(string language, bool disconnected, bool both)
    {
        using var culture = new Language(language);
        var local = new FakeAccounts();
        if (both)
        {
            local.Accounts.Add(new("Sidetto-Admin", "admin", "test"));
            local.Accounts.Add(new("Sidetto-Standard", "other", "test"));
            local.Admins.Add("admin");
            local.SelectedSid = "other";
        }
        if (disconnected)
        {
            local.Accounts.Add(new("Sidetto-Standard", "other", "test"));
            local.ChildSid = "other";
        }
        using var form = OfflineForm(local);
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
        var accounts = controls.OfType<Button>().Single(x => x.Text == UiText.LoginAccounts);
        if (accounts.Visible) accounts.PerformClick();
        panel.PerformLayout();
        var cards = controls.OfType<AccountChoice>().Where(x => x.Visible).OrderBy(x => x.Top).ToArray();
        var connect = controls.OfType<Button>().Single(x => x.Text == (disconnected ? UiText.Reconnect : UiText.Connect));
        var signOut = controls.OfType<Button>().Single(x => x.Text == UiText.SignOutChild);
        Assert.AreEqual(disconnected, signOut.Visible);
        if (disconnected)
        {
            var advanced = controls.OfType<Button>().Single(x => x.Text == UiText.Advanced);
            Assert.AreSame(connect.Parent, signOut.Parent);
            Assert.IsTrue(connect.Right < signOut.Left && signOut.Right < advanced.Left);
            Assert.AreEqual(connect.Top, signOut.Top);
            Assert.AreEqual(connect.Height, signOut.Height);
        }
        Render(panel, $"home-{language}-{disconnected}-{both}");
        Assert.HasCount(disconnected ? 1 : both ? 3 : 2, cards);
        var login = controls.OfType<SettingsActionRow>().Single(b => b.Text == UiText.Credentials);
        Assert.AreEqual(cards[0].Width, login.Width);
        Assert.IsTrue(summary.Top >= 0 && cards[^1].Bottom <= login.Top);
        Assert.IsFalse(paper.VerticalScroll.Visible || paper.HorizontalScroll.Visible, paper.DisplayRectangle.ToString());
        Assert.IsTrue(cards[0].Width > 250, cards[0].Bounds.ToString());
        StringAssert.Contains(cards[0].Text, disconnected ? "Sidetto-Standard" : "Lin");
        var deck = controls.OfType<LoginDeck>().Single();
        Assert.IsTrue(deck.Bottom <= connect.Parent!.Top);
        var bounds = deck.Bounds;
        int reflows = 0;
        summary.Parent!.Layout += (_, _) => reflows++;
        var mainStatus = controls.OfType<Label>().Single(x => x.Text == UiText.MainDesktop);
        Assert.IsFalse(mainStatus.Visible);
        summary.PerformClick();
        Assert.IsTrue(mainStatus.Visible);
        Assert.IsTrue(reflows < 8, $"One expansion caused {reflows} table layouts");
        Render(panel, $"expanded-{language}-{disconnected}-{both}");
        Assert.IsTrue(accounts.Bottom <= deck.Height);
        Assert.IsFalse(cards.Any(x => x.Visible));
        Assert.AreEqual(bounds, deck.Bounds);
        accounts.PerformClick();
        Assert.IsFalse(mainStatus.Visible);
        Assert.AreEqual(bounds, deck.Bounds);
        deck.ShowChecks(true, animate: true);
        if (SystemInformation.IsMenuAnimationEnabled)
        {
            var slide = deck.GetChildAtPoint(new Point(1, 1));
            Assert.IsNotNull(slide);
            Assert.AreNotSame(deck.Checks, slide);
            Assert.AreEqual(deck.ClientRectangle, slide.Bounds);
            Render(slide, $"slide-{language}-{disconnected}-{both}");
        }
        deck.ShowChecks(false, animate: true);
        deck.ShowChecks(false, animate: false);
        Assert.IsTrue(login.Visible && !mainStatus.Visible);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>用离屏首页点击注销并取消，切换内存快照验证身份失配和会话结束。绝不提交注销。</summary>
    [STATestMethod]
    [DataRow("zh-CN", false)]
    [DataRow("zh-CN", true)]
    [DataRow("en-US", false)]
    [DataRow("en-US", true)]
    public void DisconnectedHomeOffersSignOutForTheOriginalSession(string language, bool separate)
    {
        using var culture = new Language(language);
        var local = new FakeAccounts();
        var account = separate ? new LoginAccount("Sidetto-Standard", "standard", "test") : local.Desktop;
        if (separate) local.Accounts.Add(account);
        local.ChildSid = account.Sid;
        int confirmations = 0;
        using var form = OfflineForm(local, prompt: dialog =>
        {
            confirmations++;
            Assert.IsFalse(dialog.IsHandleCreated);
            Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
            Assert.AreEqual(DialogResult.Cancel, dialog.CancelButton!.DialogResult);
            var labels = All(dialog).OfType<Label>().Select(b => b.Text).ToArray();
            Assert.Contains(string.Format(UiText.SignOutId, FakeAccounts.Child.Id.Value), labels);
            Assert.Contains(string.Format(UiText.AccountSignOut, account.Name), labels);
            return DialogResult.Cancel;
        });
        using var home = new Panel { Size = new(424, 545) };
        using var host = new Panel { Size = new(352, 790) };
        MountDrawer(form, home, host);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        void Refresh() => typeof(ParchmentPreviewForm).GetMethod("RefreshSessionStatus", fields)!.Invoke(form, null);
        // 仅模拟预览控件准备就绪，不创建 ActiveX，不发起连接。
        typeof(ParchmentPreviewForm).GetField("_rdpPrepared", fields)!.SetValue(form, true);
        Refresh();
        var controls = All(home).OfType<Button>().ToArray();
        var accounts = controls.Single(b => b.Text == UiText.LoginAccounts);
        if (accounts.Visible) accounts.PerformClick();
        var connect = controls.Single(b => b.Text == UiText.Reconnect);
        var signOut = controls.Single(b => b.Text == UiText.SignOutChild);
        Assert.IsTrue(signOut.Visible && signOut.Enabled && connect.Enabled);
        Assert.IsTrue(connect.Parent!.Width <= home.Width);
        Render(home, $"signout-{language}-{separate}");
        home.Width = 776;
        Render(home, $"reconnect-{language}-{separate}");
        signOut.PerformClick();
        Assert.AreEqual(1, confirmations);
        Assert.AreEqual(account.Sid, local.ChildSid);
        Assert.AreEqual(UiText.Reconnect, connect.Text);
        Assert.IsTrue(signOut.Enabled && connect.Enabled);
        local.ChildSid = "unknown";
        Refresh();
        Assert.IsFalse(signOut.Enabled);
        signOut.PerformClick();
        Assert.AreEqual(1, confirmations);
        local.ChildSid = null;
        Refresh();
        Assert.AreEqual(UiText.Connect, connect.Text);
        Assert.IsFalse(signOut.Visible);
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
        int verified = 0, deleted = 0, saved = 0, used = 0;
        var account = new LoginAccount("Sidetto-Admin", "second", "test");
        using var editor = new InlineCredentialEditor(font, small, true, new(_ => { verified++; return Task.CompletedTask; }),
            _ => saved++, () => deleted++, account, true, c =>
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
        var once = items.OfType<Button>().Single(x => x.Text == UiText.ConnectOnce);
        Assert.AreEqual(0, password.TextLength);
        Assert.AreEqual(UiText.SameSecret, password.PlaceholderText);
        eye.PerformClick();
        Assert.AreEqual(0, password.TextLength);
        Assert.IsFalse(submit.Enabled || once.Enabled);
        password.Text = Guid.NewGuid().ToString("N");
        once.PerformClick();
        Assert.AreEqual(1, used);
        Assert.AreEqual(0, verified + saved + deleted + password.TextLength);
        Assert.IsFalse(submit.Enabled || once.Enabled);
        password.Text = Guid.NewGuid().ToString("N");
        submit.PerformClick();
        Assert.AreEqual(1, saved);
        Assert.AreEqual(1, verified);
        Assert.AreEqual(1, used);
        Assert.AreEqual(0, password.TextLength);
        var remove = items.OfType<Button>().Single(x => x.Text == UiText.DeleteSavedCredentials);
        remove.PerformClick();
        items.OfType<Button>().Single(x => x.Text == UiText.Cancel).PerformClick();
        Assert.AreEqual(0, deleted);
        remove.PerformClick();
        items.OfType<Button>().Single(x => x.Text == UiText.ConfirmRemove).PerformClick();
        Assert.AreEqual(1, deleted);
        Assert.IsTrue(items.OfType<TextBox>().Any(x => x.Text == account.Name && x.ReadOnly));
    }

    /// <summary>将首页与设置侧栏接到离屏面板；不显示主窗，不激活真实桌面，也不调用 Windows 凭据管理器。</summary>
    [STATestMethod]
    [DataRow("zh-CN", false, false)]
    [DataRow("en-US", false, false)]
    [DataRow("zh-CN", true, false)]
    [DataRow("en-US", true, false)]
    [DataRow("zh-CN", true, true)]
    [DataRow("en-US", true, true)]
    public void CredentialsChooseCreateOrRetainOwner(string language, bool registered, bool retained)
    {
        using var culture = new Language(language);
        var local = new FakeAccounts();
        if (registered) local.Accounts.Add(new(retained ? "Sidetto-Admin" : "Sidetto-Standard", "other", "test"));
        if (retained)
        {
            local.ChildSid = "other";
            local.Admins.Add("other");
        }
        using var form = OfflineForm(local, savedSid: local.ChildSid);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using var homeHost = new Panel { Size = new(776, 545) };
        using var host = new Panel { Size = new(348, 790) };
        MountDrawer(form, homeHost, host);
        IEnumerable<Button> Buttons() => All(host).OfType<Button>().Where(b => b.Visible);
        TextBox Password() => All(host).OfType<TextBox>().Single(x => x.AccessibleName == UiText.AccountPassword);
        var overview = All(host).OfType<PaperScrollPage>().Single();
        Assert.IsFalse(Buttons().Any(b => b.Text == UiText.ChildAccounts));
        if (retained)
        {
            var accounts = All(homeHost).OfType<Button>().Single(x => x.Text == UiText.LoginAccounts);
            if (accounts.Visible) accounts.PerformClick();
            var status = All(homeHost).OfType<AccountChoice>().Single(x => x.Visible);
            Assert.AreEqual(AccessibleRole.StaticText, status.AccessibleRole);
            Assert.IsFalse(status.TabStop || status.Enabled);
            Render(homeHost, $"retained-{language}");
            status.PerformClick();
            Assert.IsTrue(overview.Visible);
            All(homeHost).OfType<Button>().Single(x => x.Text == UiText.Credentials).PerformClick();
            Buttons().Single(b => b.AccessibleName == UiText.BackHome).PerformClick();
            typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.SetValue(form, true);
        }
        int flashes = 0;
        overview.VisibleChanged += (_, _) => { if (overview.Visible) flashes++; };
        Buttons().Single(b => b.Text == UiText.Credentials).PerformClick();
        var first = All(host).OfType<InlineCredentialEditor>().Single();
        Assert.IsFalse(Buttons().Any(b => b.Text == UiText.DeleteOwn));
        Render(first, $"credentials-{language}-{registered}-{retained}");
        if (retained)
        {
            Assert.IsTrue(Buttons().Any(b => b.Text == UiText.SignOutAction));
            Assert.AreEqual(UiText.SameSecret, Password().PlaceholderText);
            Assert.AreEqual(0, Password().TextLength);
            Assert.IsTrue(All(first).Any(x => x.Visible && x.Text == UiText.SessionRetainedOwn));
            Assert.IsFalse(Buttons().Any(b => b.Text == UiText.CreateOwn || b.Text.Contains(UiText.DesktopAccount)));
            Assert.IsTrue(All(first).OfType<TextBox>().Any(x => x.Visible && x.ReadOnly && x.Text == local.Accounts.Single().Name));
        }
        else
        {
            var original = Password();
            original.Text = Guid.NewGuid().ToString("N");
            if (registered)
            {
                Buttons().Single(b => b.Text.Contains("Sidetto-Standard")).PerformClick();
                Assert.AreEqual("other", local.SelectedSid);
                Assert.AreEqual(0, Password().TextLength);
                Assert.AreEqual(UiText.WindowsPassword, Password().PlaceholderText);
                Assert.IsFalse(Buttons().Any(b => b.Text == UiText.DeleteSavedCredentials));
                Assert.IsTrue(All(host).Any(x => x.Visible && x.Text == string.Format(UiText.LocalDomainNote, "test")));
                Assert.IsFalse(All(host).Any(x => x.Visible && x.Text == UiText.DomainOptions));
                var remove = Buttons().Single(b => b.Text == UiText.DeleteOwn);
                Assert.IsTrue(remove.Enabled);
                var once = Buttons().Single(b => b.Text == UiText.ConnectOnce);
                Assert.AreSame(once.Parent, remove.Parent);
                Assert.AreEqual(once.Bottom, remove.Top);
                Render(All(host).OfType<InlineCredentialEditor>().Single(), $"local-{language}");
                Buttons().Single(b => b.Text == UiText.ChangeRole).PerformClick();
                Buttons().Single(b => b.AccessibleName == UiText.BackCredentials).PerformClick();
                Buttons().Single(b => b.Text == UiText.CreateOwn).PerformClick();
                var roles = Buttons().OfType<AccountChoice>().OrderBy(x => x.Top).ToArray();
                Assert.IsTrue(roles[0].Enabled && !roles[1].Enabled);
                Assert.IsFalse(Buttons().Single(b => b.Text == UiText.ConfirmOwn).Enabled);
                Render(All(host).OfType<AccountEditor>().Single(), $"second-{language}");
                Buttons().Single(b => b.AccessibleName == UiText.BackCredentials).PerformClick();
                Buttons().Single(b => b.Text.Contains(UiText.DesktopAccount)).PerformClick();
                Assert.AreEqual(local.Desktop.Sid, local.SelectedSid);
            }
            else
            {
                Buttons().Single(b => b.Text == UiText.CreateOwn).PerformClick();
                Assert.IsTrue(All(host).OfType<AccountEditor>().Any());
                Assert.AreEqual(0, Password().TextLength);
                Buttons().Single(b => b.AccessibleName == UiText.BackCredentials).PerformClick();
            }
            Assert.AreEqual(0, flashes, "The overview must not appear between editors");
            Assert.IsTrue(first.IsDisposed);
            Assert.AreEqual(0, original.TextLength);
            Assert.AreEqual(0, Password().TextLength);
            Assert.AreEqual(UiText.SameSecret, Password().PlaceholderText);
        }
        Buttons().Single(b => b.AccessibleName == UiText.BackAdvanced).PerformClick();
        Assert.IsTrue(overview.Visible);
        if (retained)
        {
            // 仅改变内存快照；原子会话结束后，首页恢复为可用的账户选择。
            local.ChildSid = null;
            typeof(ParchmentPreviewForm).GetMethod("RefreshSessionStatus", fields)!.Invoke(form, null);
            var choices = All(homeHost).OfType<AccountChoice>().Where(x => x.Visible).ToArray();
            Assert.HasCount(2, choices);
            Assert.IsTrue(choices.All(x => x.TabStop && x.Enabled && x.AccessibleRole == AccessibleRole.RadioButton));
        }
        else
        {
            var switcher = All(homeHost).OfType<Button>().Single(x => x.Text == UiText.LoginAccounts);
            if (switcher.Visible) switcher.PerformClick();
            All(homeHost).OfType<Button>().Single(b => b.Text == UiText.Credentials).PerformClick();
            Buttons().Single(b => b.Text == UiText.CreateOwn).PerformClick();
            Buttons().Single(b => b.AccessibleName == UiText.BackCredentials).PerformClick();
            Buttons().Single(b => b.AccessibleName == UiText.BackHome).PerformClick();
            Assert.IsFalse((bool)typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.GetValue(form)!);
            if (!registered)
            {
                typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.SetValue(form, true);
                All(homeHost).OfType<Button>().Single(b => b.Visible && b.Text == UiText.CreateOwn).PerformClick();
                Buttons().Single(b => b.AccessibleName == UiText.BackHome).PerformClick();
                Assert.IsFalse((bool)typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.GetValue(form)!);
            }
        }
        Assert.AreEqual(0, local.Created + local.Changes + local.DeleteAttempts);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>点真实按钮，但确认和删除都由内存替身接收。先取消，再确认并检查另一账户。</summary>
    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void CancelThenDeleteOnlyTheDisplayedIndependentAccount(string language)
    {
        using var culture = new Language(language);
        var local = new FakeAccounts { SelectedSid = "standard" };
        local.Accounts.Add(new("Sidetto-Admin", "admin", "test"));
        local.Accounts.Add(new("Sidetto-Standard", "standard", "test"));
        local.Admins.Add("admin");
        List<string?> removed = [];
        int prompts = 0;
        TextBox? draft = null;
        using var form = OfflineForm(local, "standard", dialog =>
        {
            Assert.IsFalse(dialog.IsHandleCreated);
            Assert.AreNotEqual('\0', draft!.PasswordChar);
            Assert.IsTrue(All(dialog).OfType<Label>().Any(x => x.Text.Contains(local.Accounts[1].Qualified)));
            return ++prompts == 1 ? DialogResult.Cancel : DialogResult.OK;
        }, removed.Add);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(ParchmentPreviewForm).GetField("_administrator", fields)!.SetValue(form, true);
        using var home = new Panel { Size = new(776, 545) };
        using var host = new Panel { Size = new(352, 874) };
        MountDrawer(form, home, host);
        IEnumerable<Button> Buttons() => All(host).OfType<Button>().Where(b => b.Visible);
        Buttons().Single(b => b.Text == UiText.Credentials).PerformClick();
        var editor = All(host).OfType<InlineCredentialEditor>().Single();
        Render(editor, $"both-{language}");
        var remove = Buttons().Single(b => b.Text == UiText.DeleteOwn);
        var forget = Buttons().Single(b => b.Text == UiText.DeleteSavedCredentials);
        var once = Buttons().Single(b => b.Text == UiText.ConnectOnce);
        Assert.AreSame(once.Parent, forget.Parent);
        Assert.AreSame(forget.Parent, remove.Parent);
        Assert.AreEqual(once.Bottom, forget.Top);
        Assert.AreEqual(forget.Bottom, remove.Top);
        Assert.IsTrue(editor.ClientRectangle.Contains(editor.PointToClient(remove.PointToScreen(new(0, remove.Height - 1)))));
        forget.PerformClick();
        Assert.IsFalse(remove.Enabled);
        Buttons().Single(b => b.Text == UiText.Cancel).PerformClick();
        draft = All(editor).OfType<TextBox>().Single(b => b.AccessibleName == UiText.AccountPassword);
        draft.Text = Guid.NewGuid().ToString("N");
        Buttons().OfType<PasswordVisibilityButton>().Single().PerformClick();
        Assert.AreEqual('\0', draft.PasswordChar);
        remove.PerformClick();
        Assert.AreEqual(1, prompts);
        Assert.AreEqual(32, draft.TextLength);
        Assert.IsTrue(editor.Visible);
        Assert.AreEqual(0, local.DeleteAttempts + removed.Count);
        Assert.AreEqual("standard", local.SelectedSid);
        remove.PerformClick();
        Assert.AreEqual(2, prompts);
        Assert.AreEqual(1, local.DeleteAttempts);
        Assert.AreEqual("standard", removed.Single());
        Assert.AreEqual("admin", local.Accounts.Single().Sid);
        Assert.AreEqual(local.Desktop.Sid, local.SelectedSid);
        Assert.IsTrue(editor.IsDisposed);
        Assert.AreEqual(0, draft.TextLength);
        Assert.IsTrue(Buttons().Any(b => b.Text == UiText.CreateOwn));
        Assert.IsFalse(Buttons().Any(b => b.Text == UiText.DeleteOwn));
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>离屏挂载首页和设置侧栏，不创建顶层窗口。</summary>
    private static void MountDrawer(ParchmentPreviewForm form, Panel homeHost, Panel host)
    {
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        // 轮询应看到仍可见的首页，否则会走从预览退回首页、自动收起侧栏的分支。
        var paper = All(form).OfType<PaperSurface>().Single();
        homeHost.Controls.Add(paper.Parent!.Parent!);
        homeHost.CreateControl();
        typeof(ParchmentPreviewForm).GetField("_nextRdpCheck", fields)!.SetValue(form, long.MaxValue);
        var drawer = (Panel)typeof(ParchmentPreviewForm).GetField("_settingsDrawer", fields)!.GetValue(form)!;
        host.Controls.Add(drawer);
        drawer.Dock = DockStyle.Fill;
        drawer.Visible = true;
        typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.SetValue(form, true);
        host.CreateControl();
    }

    /// <summary>隔离会话、账户、存储、桌面按键、远控和连接。</summary>
    private static ParchmentPreviewForm OfflineForm(FakeAccounts local, string? savedSid = null,
        Func<PaperDialog, DialogResult>? prompt = null, Action<string?>? remove = null,
        ISharedWorkspaceService? workspace = null)
    {
        var vault = new AccountVault(sid => new(() => sid == null || sid == savedSid, () => throw new AssertFailedException(),
            _ => Assert.Fail(), () => { if (remove == null) Assert.Fail(); else remove(sid); }));
        return new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "account-check"), pollSessions: false, sessionInspector: local,
            settingsKey: @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N"), requestPreviewConnection: _ => Assert.Fail(),
            readRemoteApps: () => default, localAccounts: local, vault: vault, registerDesktopKeys: false,
            showAccountDialog: prompt ?? (_ => throw new AssertFailedException()),
            workspace: workspace ?? FakeWorkspace());
    }

    private static FakeSharedWorkspaceService FakeWorkspace()
    {
        var fake = new FakeSharedWorkspaceService();
        fake.SetLocation(Path.Combine(AppContext.BaseDirectory, "account-check", "SidettoWorkspace"));
        return fake;
    }

    private sealed class Language : IDisposable
    {
        private readonly CultureInfo _original = CultureInfo.CurrentUICulture;
        internal Language(string language) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        public void Dispose() => CultureInfo.CurrentUICulture = _original;
    }
}
