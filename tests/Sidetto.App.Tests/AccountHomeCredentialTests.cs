// 文件职责：从实际账户首页和凭据页操作离屏控件。账户、凭据存储、权限响应与连接请求全用测试替身。
using static Sidetto.App.Tests.AccountCredentialFlowTests;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>模拟存储异常带有私有路径。只保留操作和系统码，不能提交连接或把输入写入活动日志。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CredentialErrorsKeepTheWindowsCodeAndOmitInput(bool save)
    {
        _local.SelectedSid = "admin";
        string marker = Guid.NewGuid().ToString("N");
        var vault = new AccountVault(_ => new(() => !save, () => throw new System.ComponentModel.Win32Exception(5, marker),
            _ => throw new System.ComponentModel.Win32Exception(5, marker), () => Assert.Fail()));
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root, vault);
        All(root).OfType<SessionTile>().Single().PerformClick();
        if (save)
        {
            All(root).OfType<TextBox>().Single(x => x.Visible && x.AccessibleName == UiText.AccountPassword).Text = marker;
            Button(root, UiText.SaveCredentials).PerformClick();
        }
        string hint = save ? UiText.CredentialSaveRetry : UiText.ReadCredentialError;
        Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == hint));
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        string text = ((ActivityLogView)Field(form, "_eventLog")).Text;
        StringAssert.Contains(text, hint);
        StringAssert.Contains(text, "Win32 5");
        Assert.IsFalse(text.Contains(marker) || text.Contains("Sidetto-Admin"));
        Assert.IsEmpty(_requests);
    }

    /// <summary>保留已打开的编辑页，模拟连接命令再次到达，不要求首页按钮此时可见。</summary>
    private static void RequestWhileEditing(ParchmentPreviewForm form) =>
        typeof(ParchmentPreviewForm).GetMethod("ConnectPreview", Private)!.Invoke(form, [null, EventArgs.Empty]);

    /// <summary>主桌面和独立账户都能在凭据页用剩余名额，返回时不保留创建草稿。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CreateFromLoginReusesRoleLimitAndReturnsToLogin(bool separate)
    {
        if (separate) _local.SelectedSid = "admin";
        using var root = new Panel { Size = new(940, 690) };
        using var form = Create(root);
        Button(root, UiText.HomeSettings).PerformClick();
        Button(root, UiText.HomeLogin).PerformClick();
        Button(root, UiText.CreateOwn).PerformClick();
        var editor = All(root).OfType<AccountEditor>().Single();
        Assert.AreEqual(UiText.StandardRole, All(editor).OfType<AccountChoice>().Single(c => c.Enabled).Text);
        Back(root);
        Assert.IsTrue(editor.IsDisposed);
        Assert.IsTrue(Button(root, UiText.CreateOwn).Enabled);
        Assert.AreEqual(separate, All(root).Any(c => c.Visible && c.Text == UiText.DeleteOwn));
        Assert.AreEqual(0, _local.Created);
    }

    /// <summary>模拟连接命令在同一凭据页重入，最后一次选择覆盖先前意图；保留草稿，只提交一次。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LatestEntryChoiceWinsWhileFillingPassword(bool watch)
    {
        _local.SelectedSid = "admin";
        using var root = new Panel { Size = new(968, 680) };
        using var form = Create(root);
        var tile = All(root).OfType<SessionTile>().Single();
        if (watch) tile.PerformClick(); else tile.Watch.PerformClick();
        var draft = All(root).OfType<TextBox>().Single(t => t.Visible && t.AccessibleName == UiText.AccountPassword);
        draft.Text = Guid.NewGuid().ToString("N");
        typeof(ParchmentPreviewForm).GetMethod("EnterFromTile", Private)!.Invoke(form, [watch ? tile.Watch : tile, EventArgs.Empty]);
        Assert.AreEqual("Sidetto-Admin", _requests.Single());
        Assert.AreEqual(watch, ((SessionConnection)Field(form, "_connection")).Current!.WatchRequested);
        Assert.IsTrue(draft.IsDisposed);
    }

    /// <summary>两类身份在缺少管理员权限时均不得读取连接密码，已有会话也不例外。</summary>
    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void PrivilegeCheckPrecedesPasswordRead(bool separate, bool retained)
    {
        string name = separate ? "Sidetto-Admin" : _local.Desktop.Name;
        _local.SelectedSid = separate ? "admin" : null;
        if (retained) _local.ChildSid = _local.SelectedSid ?? _local.Desktop.Sid;
        int reads = 0;
        var vault = new AccountVault(sid => new(() => true, () =>
        {
            Assert.AreEqual(separate ? "admin" : null, sid);
            reads++;
            return Sample(name);
        }, _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        var errors = new List<string>();
        using var form = Create(root, vault, showError: (title, _) => errors.Add(title));
        form.DisplayPrivilegeCheck(false);
        var tile = All(root).OfType<SessionTile>().Single();
        Assert.AreEqual(retained ? UiText.Reconnect : UiText.ConnectChild, tile.Text);
        tile.PerformClick();
        Assert.AreEqual((0, 0, 0), (_dialogs, reads, _requests.Count));
        Assert.AreEqual(UiText.HomeRights, errors.Single());
        form.DisplayPrivilegeCheck(true);
        tile.PerformClick();
        Assert.AreEqual((0, 1, 1), (_dialogs, reads, _requests.Count));
        Assert.AreEqual(name, _requests.Single());
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>缺少权限时隐藏草稿；取得权限后仍可提交。两类账户都优先使用刚输入的密码。</summary>
    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void DeniedAccessKeepsDraftAndDoesNotReadSavedPassword(bool separate, bool onceButton)
    {
        if (separate) _local.SelectedSid = "admin";
        int reads = 0, writes = 0;
        var vault = new AccountVault(_ => new(() => true, () => { reads++; return null; },
            _ => writes++, () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        var errors = new List<string>();
        using var form = Create(root, vault, showError: (title, _) => errors.Add(title));
        form.DisplayPrivilegeCheck(false);
        Button(root, UiText.HomeSettings).PerformClick();
        Button(root, UiText.HomeLogin).PerformClick();
        var draft = All(root).OfType<TextBox>().Single(t => t.Visible && t.AccessibleName == UiText.AccountPassword);
        draft.Text = Guid.NewGuid().ToString("N");
        All(root).OfType<PasswordVisibilityButton>().Single(b => b.Visible).PerformClick();
        void Submit()
        {
            if (onceButton) Button(root, UiText.ConnectOnce).PerformClick();
            else RequestWhileEditing(form);
        }
        Submit();
        Assert.AreEqual(UiText.HomeRights, errors.Single());
        Assert.AreEqual((0, 0, 0, 0), (_dialogs, _requests.Count, reads, writes));
        Assert.AreEqual(32, draft.TextLength);
        Assert.AreNotEqual('\0', draft.PasswordChar);
        form.DisplayPrivilegeCheck(true);
        Submit();
        Assert.AreEqual((0, 1, 0, 0), (_dialogs, _requests.Count, reads, writes));
        Assert.AreEqual(separate ? "Sidetto-Admin" : _local.Desktop.Name, _requests.Single());
        Assert.AreEqual(0, draft.TextLength);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>主桌面留空时使用原保存项；新密码回读失败时则留在本页，不能再自动提交旧密码。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DesktopBlankDraftUsesOnlyConfirmedCredentials(bool failedSave)
    {
        int reads = 0, writes = 0;
        var vault = new AccountVault(sid => new(() => true, () =>
        {
            Assert.IsNull(sid);
            reads++;
            return Sample(_local.Desktop.Name, 'x', "test");
        }, input =>
        {
            Assert.IsNull(sid);
            Assert.AreEqual("test", input.Domain);
            writes++;
        }, () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        using var form = Create(root, vault);
        Button(root, UiText.HomeSettings).PerformClick();
        Button(root, UiText.HomeLogin).PerformClick();
        var editor = All(root).OfType<InlineCredentialEditor>().Single(c => c.Visible);
        var password = All(editor).OfType<TextBox>().Single(c => c.AccessibleName == UiText.AccountPassword);
        if (failedSave)
        {
            All(editor).OfType<SettingsSwitch>().Single(c => c.Text == UiText.DomainOptions).Checked = true;
            All(editor).OfType<TextBox>().Single(c => c.AccessibleName == UiText.Domain).Text = "test";
            password.Text = "y";
            Button(editor, UiText.SaveCredentials).PerformClick();
            Assert.IsTrue(All(editor).Any(c => c.Visible && c.Text == UiText.CredentialReadbackFailed));
        }
        Assert.AreEqual(0, password.TextLength);
        RequestWhileEditing(form);
        if (failedSave)
        {
            Assert.IsEmpty(_requests);
            Assert.IsTrue(All(editor).Any(c => c.Visible && c.Text == UiText.CredentialReadbackFailed));
            password.Text = "z";
            RequestWhileEditing(form);
        }
        Assert.AreEqual(_local.Desktop.Name, _requests.Single());
        Assert.AreEqual((failedSave ? 1 : 0, 1), (writes, reads));
        Assert.IsTrue(editor.IsDisposed);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>第一次显示凭据页、再次请求、填入后提交共用同一页，不读取其他账户或重复发起连接。</summary>
    [STATestMethod]
    [DataRow("none")]
    [DataRow("gone")]
    [DataRow("owner")]
    [DataRow("unreadable")]
    public void MissingOrUnreadablePasswordIsActionableOnTheOpenPage(string entry)
    {
        _local.SelectedSid = "admin";
        int reads = 0;
        var vault = new AccountVault(sid => new(() => entry != "none", () =>
        {
            Assert.AreEqual("admin", sid);
            reads++;
            return entry switch
            {
                "gone" => null,
                "owner" => Sample(_local.Desktop.Name),
                "unreadable" => throw new IOException(UiText.CredentialReadbackFailed),
                _ => throw new AssertFailedException("没有保存项时不应请求密码。")
            };
        }, _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        using var form = Create(root, vault);
        All(root).OfType<SessionTile>().Single().PerformClick();
        var editor = All(root).OfType<InlineCredentialEditor>().Single(e => e.Visible);
        var password = All(editor).OfType<TextBox>().Single(t => t.AccessibleName == UiText.AccountPassword);
        string feedback = entry switch
        {
            "owner" => UiText.WrongSavedOwner,
            "unreadable" => UiText.CredentialReadbackFailed,
            _ => UiText.EnterPassword
        };
        Assert.IsTrue(All(editor).Any(c => c.Visible && c.Text == feedback));
        password.Text = "x";
        password.Clear();
        Assert.IsFalse(All(editor).Any(c => c.Visible && c.Text == feedback));
        RequestWhileEditing(form);
        Assert.AreSame(editor, All(root).OfType<InlineCredentialEditor>().Single(e => e.Visible));
        Assert.IsTrue(All(editor).Any(c => c.Visible && c.Text == feedback));
        Assert.IsEmpty(_requests);
        password.Text = "y";
        RequestWhileEditing(form);
        Assert.AreEqual("Sidetto-Admin", _requests.Single());
        Assert.AreEqual(entry == "none" ? 0 : 2, reads);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>首页显示后若出现另一身份的会话，不能读密码或直接替换连接目标。</summary>
    [STATestMethod]
    public void NewOwnerBeforeClickInvalidatesRequest()
    {
        _local.SelectedSid = "admin";
        var errors = new List<(string, string)>();
        using var root = new Panel { Size = new(1024, 720) };
        using var form = Create(root, new AccountVault(_ => new(() => true,
            () => throw new AssertFailedException("会话归属已变化。"), _ => Assert.Fail(), () => Assert.Fail())),
            showError: (title, message) => errors.Add((title, message)));
        _local.ChildSid = _local.Desktop.Sid;
        var tile = All(root).OfType<SessionTile>().Single();
        tile.PerformClick();
        Assert.AreEqual((UiText.ConnectError, UiText.OwnerMismatch), errors.Single());
        Assert.IsEmpty(_requests);
        Assert.AreEqual(UiText.Reconnect, tile.Text);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>模拟注销命令被系统拒绝。首页仍绑定原子会话，再点「重新连接」只发出一次原账户请求。</summary>
    [STATestMethod]
    public void ReconnectAfterFailedSignOutUsesOriginalIndependentOwner()
    {
        _local.SelectedSid = _local.Desktop.Sid;
        _local.ChildSid = "admin";
        int attempts = 0;
        var errors = new List<(string, string)>();
        var vault = new AccountVault(sid => new(() => true, () =>
        {
            Assert.AreEqual("admin", sid);
            return Sample("Sidetto-Admin");
        }, _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        using var form = Create(root, vault, showError: (title, message) => errors.Add((title, message)),
            signOutSession: id =>
            {
                Assert.AreEqual(FakeAccounts.Child.Id, id);
                attempts++;
                throw new UnauthorizedAccessException("denied");
            });
        _answers.Add(DialogResult.OK);
        Button(root, UiText.SignOutChild).PerformClick();
        Assert.AreEqual(1, attempts);
        Assert.AreEqual((UiText.SignOutError, "denied"), errors.Single());
        Assert.IsEmpty(_requests);
        Assert.AreEqual("admin", _local.ChildSid);
        var tile = All(root).OfType<SessionTile>().Single();
        Assert.AreEqual(UiText.Reconnect, tile.Text);
        Assert.IsTrue(Button(root, UiText.SignOutChild).Enabled);
        tile.PerformClick();
        Assert.AreEqual("Sidetto-Admin", _requests.Single());
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, _local.Created + _local.DeleteAttempts + _local.Changes);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>旧会话消失后创建标准用户。模拟保存失败或回读不一致时仍能补填并只连接一次。</summary>
    [STATestMethod]
    [DataRow("skip")]
    [DataRow("write")]
    [DataRow("missing")]
    [DataRow("stale")]
    [DataRow("ok")]
    public void CreatingSecondAccountKeepsOnlyItsOwnCredential(string outcome)
    {
        _local.SelectedSid = _local.ChildSid = "admin";
        int writes = 0;
        var vault = new AccountVault(sid => new(
            () => sid == "admin" || writes > 0 && outcome is "stale" or "ok",
            () =>
            {
                Assert.AreEqual(_local.Accounts[1].Sid, sid);
                if (outcome == "missing" || writes == 0) return null;
                return Sample(_local.Accounts[1].Name, outcome == "stale" ? 'y' : 'x', Environment.MachineName);
            },
            input =>
            {
                Assert.AreEqual(_local.Accounts[1].Sid, sid);
                Assert.AreEqual(_local.Accounts[1].Name, input.UserName);
                writes++;
                if (outcome == "write") throw new System.ComponentModel.Win32Exception(5);
            }, () => Assert.Fail()));
        using var root = new Panel { Size = new(1024, 720) };
        using var form = Create(root, vault);
        var tile = All(root).OfType<SessionTile>().Single();
        Assert.AreEqual(UiText.Reconnect, tile.Text);
        _local.ChildSid = null;
        Refresh(form);
        Assert.AreEqual(UiText.ConnectChild, tile.Text);
        _answers.Add(DialogResult.OK);
        Button(root, UiText.HomeAdd).PerformClick();
        var editor = All(root).OfType<AccountEditor>().Single();
        All(editor).OfType<AccountChoice>().Single(b => b.Enabled).PerformClick();
        All(editor).OfType<SettingsSwitch>().Single(x => x.Text == UiText.StoreHere).Checked = outcome != "skip";
        TextBox Password() => All(root).OfType<TextBox>().Single(c => c.Visible && c.AccessibleName == UiText.AccountPassword);
        Password().Text = "x";
        Button(root, UiText.ConfirmOwn).PerformClick();
        Assert.AreEqual(1, _local.Created);
        Assert.IsEmpty(_local.RemoteChanges);
        Assert.AreEqual(_local.Accounts[1].Sid, _local.SelectedSid);
        Assert.IsFalse(_local.Admins.Contains(_local.SelectedSid!));
        Assert.IsEmpty(_requests);
        if (outcome is "skip" or "ok") tile.PerformClick();
        else Assert.IsTrue(All(root).Any(c => c.Visible && c.Text == UiText.LocalSaveFailed));
        if (outcome != "ok")
        {
            Assert.AreEqual(0, Password().TextLength);
            Password().Text = "y";
            Button(root, UiText.ConnectOnce).PerformClick();
        }
        Assert.AreEqual(_local.Accounts[1].Name, _requests.Single());
        Assert.AreEqual(outcome == "skip" ? 0 : 1, writes);
        Assert.IsFalse(form.IsHandleCreated);
    }
}
