// 文件职责：离屏校验共享工作区对话框、子页的中英文与缩放布局，不创建顶层窗口。
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class WorkspaceLayoutTests
{
    private static IEnumerable<Control> All(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => All(child).Prepend(child));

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
    public void MoveDialogDefaultsAndDependency(string language, int scale)
    {
        using var culture = new Language(language);
        using var dialog = new WorkspaceMoveDialog(@"C:\Users\Public\SidettoWorkspace", @"D:\Shared\Workspace");
        Assert.IsNotNull(dialog.CancelButton);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        Assert.AreSame(dialog.CancelButton, dialog.ActiveControl as IButtonControl);
        Assert.IsTrue(dialog.TransferToggle.Checked);
        Assert.IsFalse(dialog.KeepToggle.Checked);
        Assert.IsTrue(dialog.KeepToggle.Enabled);
        Assert.IsTrue(dialog.MigrateButton.Enabled);
        Assert.AreEqual(UiText.WorkspaceMoveExplanationMove, dialog.Explanation.Text);

        dialog.TransferToggle.Checked = false;
        Assert.IsFalse(dialog.KeepToggle.Enabled);
        Assert.IsFalse(dialog.KeepToggle.Checked);
        Assert.IsFalse(dialog.MigrateButton.Enabled);
        Assert.AreEqual(UiText.WorkspaceMoveExplanationSwitchOnly, dialog.Explanation.Text);

        dialog.TransferToggle.Checked = true;
        Assert.IsTrue(dialog.KeepToggle.Enabled);
        Assert.IsTrue(dialog.MigrateButton.Enabled);
        dialog.KeepToggle.Checked = true;
        Assert.AreEqual(UiText.WorkspaceMoveExplanationCopy, dialog.Explanation.Text);
        Assert.AreEqual(WorkspaceMoveChoice.Cancel, dialog.Choice, "未点击操作按钮时关闭对话框必须视为取消");

        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
        panel.Controls.Add(grid);
        panel.CreateControl();
        panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
        Render(panel, $"workspace-move-{language}-{scale}");
        Assert.IsFalse(dialog.IsHandleCreated);
        Assert.IsTrue(All(panel).OfType<CheckBox>().Count() >= 2);
        Assert.IsTrue(All(panel).OfType<Button>().Any(button => button.Text == UiText.WorkspaceMoveAction));
        Assert.IsTrue(All(panel).OfType<Button>().Any(button => button.Text == UiText.WorkspaceSwitchOnly));
        Assert.IsTrue(All(panel).OfType<Button>().Any(button => button.Text == UiText.Cancel));
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void ConflictDialogListsItemsAndDefaultsToCancel(string language)
    {
        using var culture = new Language(language);
        WorkspaceConflict[] conflicts =
        [
            new(Path.Combine("docs", "a.txt"), WorkspaceConflictKind.FileExists),
            new("folder", WorkspaceConflictKind.DirectoryVsFile),
        ];
        using var dialog = new WorkspaceConflictDialog(conflicts);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        Assert.AreSame(dialog.CancelButton, dialog.ActiveControl as IButtonControl);
        Assert.AreEqual(WorkspaceConflictChoice.Skip, dialog.SelectedChoice);
        Assert.IsTrue(dialog.SkipOption.Selected);
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
        panel.Controls.Add(grid);
        panel.CreateControl();
        panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
        dialog.OverwriteOption.PerformClick();
        Assert.AreEqual(WorkspaceConflictChoice.Overwrite, dialog.SelectedChoice);
        Assert.IsTrue(dialog.OverwriteOption.Selected);
        Assert.IsFalse(dialog.SkipOption.Selected);
        dialog.RenameOption.PerformClick();
        Assert.AreEqual(WorkspaceConflictChoice.Rename, dialog.SelectedChoice);
        Assert.IsTrue(dialog.RenameOption.Selected);
        Assert.IsFalse(dialog.OverwriteOption.Selected);
        Render(panel, $"workspace-conflict-{language}");
        string text = string.Join("\n", All(panel).OfType<RichTextBox>().Select(box => box.Text));
        StringAssert.Contains(text, conflicts[0].RelativePath);
        StringAssert.Contains(text, conflicts[1].RelativePath);
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    /// <summary>已存在的目标和批内同名同时出现时，整批不能选覆盖；保留跳过和重命名。</summary>
    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void BatchConflictsDoNotOfferOverwrite(string language)
    {
        using var culture = new Language(language);
        using var dialog = new WorkspaceConflictDialog([new("x.txt", WorkspaceConflictKind.Batch),
            new("y.txt", WorkspaceConflictKind.FileExists)]);
        Assert.IsFalse(dialog.OverwriteOption.Enabled);
        Assert.IsTrue(dialog.SkipOption.Selected);
        Assert.IsTrue(dialog.RenameOption.Enabled);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    [STATestMethod]
    [DataRow("zh-CN", false)]
    [DataRow("en-US", false)]
    [DataRow("zh-CN", true)]
    [DataRow("en-US", true)]
    public void PermissionDialogShowsPathAccountsAndGrantOption(string language, bool canGrant)
    {
        using var culture = new Language(language);
        var missing = new List<WorkspaceAccountCheck>
        {
            new(new WorkspaceAccount(new LoginAccount("Sidetto-Admin", "S-1-5-21-admin", "PC"), true),
                false, UiText.WorkspaceAccessDenied),
            new(new WorkspaceAccount(new LoginAccount("Sidetto-Standard", "S-1-5-21-user", "PC"), false),
                false, UiText.WorkspaceAccessDenied),
        };
        using var dialog = new WorkspacePermissionDialog(@"E:\Shared", missing, canGrant);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        Assert.AreEqual(canGrant, dialog.CanGrant);
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
        panel.Controls.Add(grid);
        panel.CreateControl();
        panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
        Render(panel, $"workspace-permission-{language}-{canGrant}");
        string labels = string.Join("\n", All(panel).Where(c => c is Label or PaperTextView).Select(c => c.Text));
        StringAssert.Contains(labels, @"E:\Shared");
        StringAssert.Contains(labels, "Sidetto-Admin");
        StringAssert.Contains(labels, "Sidetto-Standard");
        bool hasGrant = All(panel).OfType<Button>().Any(button => button.Text == UiText.WorkspaceGrantAccess);
        Assert.AreEqual(canGrant, hasGrant);
        StringAssert.Contains(labels, canGrant ? UiText.WorkspaceGrantScope : UiText.WorkspaceGrantAdminRequired);
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    [STATestMethod]
    [DataRow("zh-CN", true)]
    [DataRow("en-US", true)]
    [DataRow("zh-CN", false)]
    [DataRow("en-US", false)]
    public void LockedDialogListsFilesAndChoices(string language, bool allowSwitchOnly)
    {
        using var culture = new Language(language);
        WorkspaceLockedFile[] files = [new(@"C:\Work\busy.txt", ["app (PID 7)"])];
        using var dialog = new WorkspaceLockedDialog(files, allowSwitchOnly);
        Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        using var panel = new Panel { Width = grid.PreferredSize.Width, BackColor = dialog.BackColor };
        panel.Controls.Add(grid);
        panel.CreateControl();
        panel.Height = grid.GetPreferredSize(new(panel.Width, 0)).Height;
        Render(panel, $"workspace-locked-{language}-{allowSwitchOnly}");
        string labels = string.Join("\n", All(panel).OfType<Label>().Select(label => label.Text));
        StringAssert.Contains(labels, @"C:\Work\busy.txt");
        StringAssert.Contains(labels, "app (PID 7)");
        Assert.IsTrue(All(panel).OfType<Button>().Any(button => button.Text == UiText.WorkspaceLockedRetry));
        Assert.AreEqual(allowSwitchOnly, All(panel).OfType<Button>().Any(button => button.Text == UiText.WorkspaceSwitchOnly));
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void ProgressDialogHasStatusPathAndCancel(string language)
    {
        using var culture = new Language(language);
        using var dialog = new WorkspaceProgressDialog();
        var controls = All(dialog).ToArray();
        Assert.IsTrue(controls.OfType<ProgressBar>().Any());
        Assert.IsTrue(controls.OfType<Label>().Any(label => label.Text == UiText.WorkspaceProgressTitle));
        Assert.IsTrue(controls.OfType<Button>().Any(button => button.Text == UiText.WorkspaceProgressCancel));
        Assert.IsFalse(dialog.IsHandleCreated);
        using var panel = new Panel { Size = new Size(500, 260), BackColor = dialog.BackColor };
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        dialog.Controls.Remove(grid);
        panel.Controls.Add(grid);
        panel.CreateControl();
        Render(panel, $"workspace-progress-{language}");
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void DrawerWorkspacePageShowsPathAndActionsOffscreen(string language)
    {
        using var culture = new Language(language);
        var fake = new FakeSharedWorkspaceService();
        string workspace = Path.Combine(Path.GetTempPath(), "SidettoFakePublic", "SidettoWorkspace");
        fake.SetLocation(workspace);
        var local = new FakeAccounts();
        using var form = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "workspace-check"), pollSessions: false, sessionInspector: local,
            settingsKey: @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N"), requestPreviewConnection: _ => Assert.Fail(),
            readRemoteApps: () => default, localAccounts: local,
            vault: new AccountVault(sid => new(() => sid == null, () => throw new AssertFailedException(),
                _ => Assert.Fail(), () => Assert.Fail())), registerDesktopKeys: false,
            showAccountDialog: _ => throw new AssertFailedException(),
            workspace: fake);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using var home = new Panel { Size = new(776, 545) };
        using var host = new Panel { Size = new(352, 900) };
        var paper = All(form).OfType<PaperSurface>().Single();
        home.Controls.Add(paper.Parent!.Parent!);
        home.CreateControl();
        typeof(ParchmentPreviewForm).GetField("_nextRdpCheck", fields)!.SetValue(form, long.MaxValue);
        var drawer = (Panel)typeof(ParchmentPreviewForm).GetField("_settingsDrawer", fields)!.GetValue(form)!;
        host.Controls.Add(drawer);
        drawer.Dock = DockStyle.Fill;
        drawer.Visible = true;
        typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.SetValue(form, true);
        host.CreateControl();
        var row = All(host).OfType<Button>().Single(button => button.Text == UiText.Workspace);
        Assert.IsTrue(row.Enabled);
        row.PerformClick();
        host.PerformLayout();
        var paths = All(host).OfType<Label>().Where(label => label.Text == workspace).ToArray();
        Assert.IsTrue(paths.Length > 0, "工作区子页应显示完整路径");
        Assert.IsTrue(All(host).OfType<Button>().Any(button => button.Text == UiText.WorkspaceOpenFolder));
        Assert.IsTrue(All(host).OfType<Button>().Any(button => button.Text == UiText.WorkspaceChangeLocation));
        Assert.IsTrue(All(host).OfType<Button>().Any(button => button.Text == UiText.WorkspacePickFiles && button.Enabled));
        Assert.IsTrue(All(host).OfType<Button>().Any(button => button.Text == UiText.WorkspacePickFolders && button.Enabled));
        var selector = All(host).OfType<PaperComboBox>().Single(box => box.AccessibleName == UiText.WorkspaceImportMode);
        Assert.AreEqual(UiText.WorkspaceImportAsk, selector.ConfirmedItem);
        Assert.IsTrue(selector.Enabled);
        var open = All(host).OfType<Button>().Single(button => button.Text == UiText.WorkspaceOpenFolder);
        open.PerformClick();
        Assert.AreEqual(workspace, fake.OpenedFolder);
        var dropBox = All(host).OfType<WorkspaceDropBox>().Single();
        Assert.IsTrue(dropBox.AcceptsDrop && dropBox.Enabled);
        Assert.IsTrue(dropBox.Width > 200 && dropBox.Height > 0, dropBox.Bounds.ToString());
        Assert.IsFalse(dropBox.Highlighted || dropBox.Busy);
        Render(host, $"workspace-page-{language}");
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>权限按钮先说明账户和目录。取消不授权，再次确认只提交刚展示的工作区。</summary>
    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void GrantButtonRequiresExplicitConsent(string language)
    {
        using var culture = new Language(language);
        var workspace = new FakeSharedWorkspaceService();
        workspace.SetLocation(Path.Combine(Path.GetTempPath(), "SidettoFakePublic", "Workspace"));
        var local = new FakeAccounts();
        var account = new LoginAccount("Standard", "S-standard", "PC");
        local.Accounts.Add(account);
        workspace.AccessReport = new(workspace.CurrentPath,
            [new(new(account, false), false, UiText.WorkspaceAccessDenied)], null);
        int prompts = 0;
        using var form = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(),
            Path.Combine(AppContext.BaseDirectory, "workspace-check"), pollSessions: false, sessionInspector: local,
            settingsKey: @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N"), requestPreviewConnection: _ => Assert.Fail(),
            readRemoteApps: () => default, localAccounts: local,
            vault: new AccountVault(sid => new(() => sid == null, () => throw new AssertFailedException(),
                _ => Assert.Fail(), () => Assert.Fail())), registerDesktopKeys: false,
            showAccountDialog: dialog =>
            {
                Assert.IsInstanceOfType<WorkspacePermissionDialog>(dialog);
                Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
                return ++prompts == 1 ? DialogResult.Cancel : DialogResult.OK;
            }, workspace: workspace);
        form.DisplayPrivilegeCheck(true);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        using var home = new Panel { Size = new(776, 545) };
        using var host = new Panel { Size = new(352, 900) };
        var paper = All(form).OfType<PaperSurface>().Single();
        home.Controls.Add(paper.Parent!.Parent!);
        home.CreateControl();
        typeof(ParchmentPreviewForm).GetField("_nextRdpCheck", fields)!.SetValue(form, long.MaxValue);
        var drawer = (Panel)typeof(ParchmentPreviewForm).GetField("_settingsDrawer", fields)!.GetValue(form)!;
        host.Controls.Add(drawer);
        drawer.Dock = DockStyle.Fill;
        drawer.Visible = true;
        typeof(ParchmentPreviewForm).GetField("_drawerOpen", fields)!.SetValue(form, true);
        host.CreateControl();
        All(host).OfType<Button>().Single(button => button.Text == UiText.Workspace).PerformClick();
        Assert.AreEqual(0, prompts);
        var grant = All(host).OfType<Button>().Single(button => button.Text == UiText.WorkspaceGrantAccess);
        Assert.IsTrue(grant.Visible && grant.Enabled);
        grant.PerformClick();
        Assert.AreEqual(1, prompts);
        Assert.IsEmpty(workspace.GrantedTargets);
        grant.PerformClick();
        Assert.AreEqual(2, prompts);
        CollectionAssert.AreEqual(new[] { workspace.CurrentPath }, workspace.GrantedTargets);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>对话框默认取消；选择器与导入提示按个人偏好同步，来自权限较低窗口的拖入仍需核对。</summary>
    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void ImportPreferencesAndConsentUseTheSameMethod(string language)
    {
        using var culture = new Language(language);
        string key = @"Software\Sidetto.Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using var page = new TableLayoutPanel();
            using var title = TheatreTypography.Create(11, FontStyle.Bold);
            using var small = TheatreTypography.Create(9);
            var preferences = new PreviewPreferences(key);
            var controls = new WorkspaceImportControls(page, title, small, small, preferences, (_, message) => Assert.Fail(message));
            controls.SetBusy(false);
            var selector = All(page).OfType<PaperComboBox>().Single();
            var box = All(page).OfType<WorkspaceDropBox>().Single();
            const DragDropEffects both = DragDropEffects.Move | DragDropEffects.Copy;
            string[] paths = [@"C:\Work\Code", @"C:\Work\two.txt"];
            const string target = @"D:\Shared";
            DialogResult Choose(PaperDialog dialog)
            {
                Assert.AreSame(dialog.CancelButton, dialog.AcceptButton);
                Assert.AreSame(dialog.CancelButton, dialog.ActiveControl as IButtonControl);
                string body = string.Join("\n", All(dialog).Where(c => c is Label or PaperTextView).Select(c => c.Text));
                StringAssert.Contains(body, paths[0]);
                StringAssert.Contains(body, paths[1]);
                StringAssert.Contains(body, target);
                Assert.IsTrue(All(dialog).OfType<Button>().Any(b => b.Text == UiText.WorkspaceImportCopy));
                Assert.IsTrue(All(dialog).OfType<Button>().Any(b => b.Text == UiText.WorkspaceImportMove));
                All(dialog).OfType<CheckBox>().Single().Checked = true;
                return DialogResult.OK;
            }
            Assert.IsNull(controls.Confirm(paths, target, both, true, _ => DialogResult.Cancel, out bool remember));
            Assert.IsFalse(remember);
            var request = controls.Confirm(paths, target, both, true, Choose, out remember);
            Assert.AreEqual(WorkspaceTransferMode.Copy, request!.Mode);
            Assert.IsTrue(remember);
            Assert.AreEqual(WorkspaceImportPreference.Ask, new PreviewPreferences(key).WorkspaceImport);
            controls.Remember(request.Mode);
            Assert.AreEqual(WorkspaceImportPreference.Copy, new PreviewPreferences(key).WorkspaceImport);
            Assert.AreEqual(UiText.WorkspaceImportCopyHint, box.AccessibleDescription);
            Assert.AreEqual(WorkspaceTransferMode.Copy,
                controls.Confirm(paths, target, both, false, _ => throw new AssertFailedException(), out _)!.Mode);
            selector.SelectedItem = UiText.WorkspaceImportMove;
            Assert.AreEqual(WorkspaceImportPreference.Move, new PreviewPreferences(key).WorkspaceImport);
            Assert.AreEqual(UiText.WorkspaceImportMoveHint, box.AccessibleDescription);
            int prompts = 0;
            var confirmed = controls.Confirm(paths, target, both, true, dialog =>
            {
                prompts++;
                Assert.IsFalse(All(dialog).OfType<Button>().Any(b => b.Text == UiText.WorkspaceImportCopy));
                Assert.IsTrue(All(dialog).OfType<Button>().Any(b => b.Text == UiText.WorkspaceImportMove));
                return DialogResult.Yes;
            }, out remember);
            Assert.AreEqual(1, prompts);
            Assert.AreEqual(WorkspaceTransferMode.Move, confirmed!.Mode);
            Assert.IsFalse(remember);
            Assert.IsNull(controls.Confirm(paths, target, DragDropEffects.Copy, true, _ => throw new AssertFailedException(), out _));
            using var stored = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, writable: true);
            stored!.SetValue("WorkspaceImport", 42);
            Assert.AreEqual(WorkspaceImportPreference.Ask, new PreviewPreferences(key).WorkspaceImport);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(key, false); }
    }

    [STATestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public void DropBoxStatesAndFileDropExtraction(string language)
    {
        using var culture = new Language(language);
        using var title = TheatreTypography.Create(11, FontStyle.Bold);
        using var small = TheatreTypography.Create(9);
        using var box = new WorkspaceDropBox(title, small, useOleDrop: true);
        using var legacy = new WorkspaceDropBox(title, small, useOleDrop: false);
        Assert.IsFalse(legacy.AllowDrop, "提权模式不能注册 OLE IDropTarget，否则 UIPI 会阻止拖放");
        Assert.IsTrue(legacy.AcceptsDrop);
        using var panel = new Panel { Size = new Size(340, 150), BackColor = PaperFieldSurface.Paper };
        box.Dock = DockStyle.Top;
        panel.Controls.Add(box);
        panel.CreateControl();
        Assert.IsTrue(box.AllowDrop);
        Assert.IsFalse(box.Highlighted || box.Busy);
        Assert.AreEqual(UiText.WorkspaceDropBoxTitle, box.AccessibleName);
        box.SimulateDragState(true);
        Assert.IsTrue(box.Highlighted);
        Render(panel, $"workspace-dropbox-active-{language}");
        box.SimulateDragState(false);
        Assert.IsFalse(box.Highlighted);
        Render(panel, $"workspace-dropbox-{language}");
        box.SetBusy(true);
        Assert.IsTrue(box.Busy);
        Assert.IsFalse(box.AcceptsDrop || box.Highlighted);
        Assert.IsTrue(box.Enabled, "忙碌状态不应通过 Enabled=false 导致 OLE 拖放目标未注册");
        Assert.AreEqual(UiText.WorkspaceDropBoxBusy, box.AccessibleName);
        box.SetBusy(false);
        Assert.IsTrue(box.Enabled && box.AcceptsDrop && !box.Busy);
        Assert.AreEqual(UiText.WorkspaceDropBoxTitle, box.AccessibleName);

        var data = new DataObject(DataFormats.FileDrop, new[] { @"C:\A Folder\one.txt", "" });
        var extracted = WorkspaceDropBox.ExtractPaths(data);
        Assert.HasCount(1, extracted);
        Assert.AreEqual(@"C:\A Folder\one.txt", extracted[0]);
        Assert.IsEmpty(WorkspaceDropBox.ExtractPaths(new DataObject()));
        Assert.IsEmpty(WorkspaceDropBox.ExtractPaths(null));
        Assert.AreEqual(DragDropEffects.Copy, box.PreviewDragEffect(data, DragDropEffects.Copy | DragDropEffects.Move));
        Assert.IsTrue(box.Highlighted);
        Assert.AreEqual(DragDropEffects.Copy, box.PreviewDragEffect(data, DragDropEffects.Copy));
        box.SetPreference(WorkspaceImportPreference.Move);
        Assert.AreEqual(DragDropEffects.Move, box.PreviewDragEffect(data, DragDropEffects.Copy | DragDropEffects.Move));
        Assert.AreEqual(DragDropEffects.None, box.PreviewDragEffect(data, DragDropEffects.Copy));
        Assert.IsFalse(box.Highlighted);
        box.SetPreference(WorkspaceImportPreference.Copy);
        Assert.AreEqual(DragDropEffects.Copy, box.PreviewDragEffect(data, DragDropEffects.Copy | DragDropEffects.Move));
        Assert.AreEqual(DragDropEffects.None, box.PreviewDragEffect(data, DragDropEffects.Move));
        Assert.AreEqual(DragDropEffects.None, box.PreviewDragEffect(new DataObject(), DragDropEffects.Move | DragDropEffects.Copy));
        box.SetBusy(true);
        Assert.AreEqual(DragDropEffects.None, box.PreviewDragEffect(data, DragDropEffects.Move));
        box.SetBusy(false);

        string[] paths = [@"C:\A Folder\one.txt", @"D:\two.txt"];
        byte[] payload = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
        const int headerSize = 20;
        nint hGlobal = Marshal.AllocHGlobal(headerSize + payload.Length);
        try
        {
            Marshal.WriteInt32(hGlobal, 0, headerSize);
            Marshal.WriteInt32(hGlobal, 4, 0);
            Marshal.WriteInt32(hGlobal, 8, 0);
            Marshal.WriteInt32(hGlobal, 12, 0);
            Marshal.WriteInt32(hGlobal, 16, 1);
            Marshal.Copy(payload, 0, hGlobal + headerSize, payload.Length);
            CollectionAssert.AreEqual(paths, WorkspaceDropBox.ExtractHDrop(hGlobal).ToArray());
        }
        finally { Marshal.FreeHGlobal(hGlobal); }
        Assert.IsEmpty(WorkspaceDropBox.ExtractHDrop(0));
    }

    private sealed class Language : IDisposable
    {
        private readonly CultureInfo _original = CultureInfo.CurrentUICulture;
        internal Language(string language) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        public void Dispose() => CultureInfo.CurrentUICulture = _original;
    }
}
