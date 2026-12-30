// 文件职责：首页显示当前登录身份，切换前核实是否已有子会话；独立账户只启用已隔离的功能。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly SessionAccounts _accounts;
    private AccountChoice _mainChoice = null!;
    private readonly AccountChoice[] _ownChoices = new AccountChoice[LocalProfile.Limit];
    private LoginDeck _loginDeck = null!;
    private SettingsActionRow _loginRow = null!;
    private SettingsActionRow? _credentialSignOut;
    private SettingsCaption _accountNotice = null!;
    private PaperInfoButton? _accountHelp;
    private PaperCommandButton _checkSummary = null!;
    private TableLayoutPanel _checkRows = null!;
    private bool _checksExpanded, _checksFailed, _checkError, _updatingChecks;
    private Action? _arrangeLogin;
    private LoginAccount? _connectingAccount => _coordinator.Owner;
    private LoginAccount? _displayAccount;
    private SessionId? _displaySession;
    private IReadOnlyList<LocalProfile> _displayProfiles = [];
    private string? _displayProblem;
    private AccountAccess _access;
    private LoginEntry SelectedStore => _vault.For(_accounts);
    private string SelectedCaption => (_accounts.Separate ? UiText.OwnAccount : UiText.DesktopAccount) + " · " + _accounts.Selected.Name;

    /// <summary>说明按钮只打开原有的纸面提示，不冒泡到创建入口。</summary>
    private PaperInfoButton AccountHelp() => new(_drawerArrowFont, _labelFont, UiText.OwnAccount,
        UiText.SeparateInfo, footer: UiText.SeparateLimits);

    /// <summary>保留原检查结果和修复按钮，正常时只展示摘要。</summary>
    private void BuildAccountHome(TableLayoutPanel card)
    {
        _loginDeck = new LoginDeck(CardLight, _checkRows.BackgroundImage);
        card.Controls.Add(_loginDeck, 0, 1);
        _checkSummary = SwitchPage(false);
        _mainChoice = new(_sectionFont, _labelFont, _drawerArrowFont, "\uE7F4", (_, _) => SelectAccount(_accounts.Desktop));
        for (int i = 0; i < _ownChoices.Length; i++)
        {
            _ownChoices[i] = new(_sectionFont, _labelFont, _drawerArrowFont, "\uE77B", (sender, _) =>
            {
                if (sender is AccountChoice { Tag: LoginAccount account }) SelectAccount(account);
                else EditAccount(true);
            }, i == 0 ? AccountHelp() : null);
        }
        _loginRow = new SettingsActionRow(UiText.Credentials, _bodyFont, ManageCredentials, true)
            { Anchor = AnchorStyles.Left | AnchorStyles.Right };
        DrawerMetrics.Margin(_loginRow, 0, 8, 0, 0);
        _accountNotice = SettingsCaption.Footnote("", _labelFont);
        Populate(_loginDeck.Accounts, [_checkSummary, _mainChoice, .. _ownChoices, _loginRow, _accountNotice]);
        Populate(_loginDeck.Checks, [_checkRows, SwitchPage(true)]);
        ShowChecks(false);

        PaperCommandButton SwitchPage(bool up)
        {
            var button = new PaperCommandButton
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.None,
                Text = up ? UiText.LoginAccounts : "", Font = _bodyFont,
                ForeColor = up ? PaperFieldSurface.Ink : PaperFieldSurface.EditableInk
            };
            button.SetExpanded(up);
            button.Click += (_, _) => ShowChecks(!up, animate: IsHandleCreated);
            DrawerMetrics.Bind(button, () =>
            {
                button.MinimumSize = new Size(0, DrawerMetrics.RowHeight(button, 36));
                button.Padding = DrawerMetrics.Space(button, 14, 0, 34, 0);
            });
            DrawerMetrics.Margin(button, 0, up ? 8 : 0, 0, up ? 0 : 8);
            return button;
        }

        static void Populate(TableLayoutPanel page, Control[] items)
        {
            page.SuspendLayout();
            page.RowCount = items.Length + 2;
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            for (int i = 0; i < items.Length; i++)
            {
                page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                page.Controls.Add(items[i], 0, i + 1);
            }
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            page.ResumeLayout(false);
        }
    }

    /// <summary>检查和账户只显示一层，控件的可用状态在切换时保留。</summary>
    private void ShowChecks(bool expanded, bool animate = false)
    {
        _updatingChecks = true;
        try
        {
            _checksExpanded = expanded;
            _checkSummary.Text = _checksFailed ? UiText.ChecksReview : "✓  " + UiText.ChecksPassed;
            _loginDeck.ShowChecks(expanded, animate);
        }
        finally { _updatingChecks = false; }
    }

    /// <summary>新问题出现时自动展开，轮询不会反复覆盖手动折叠。</summary>
    private void UpdateChecks()
    {
        var checks = new[] { _privilegeIcon, _checkCapabilityIcon, _checkRdpIcon, _checkParentIcon, _checkCredentialIcon };
        _checkError = _accounts.Problem != null || checks.Any(x => x?.Tag is CheckResult.Error);
        bool failed = _checkError || checks.Any(x => x?.Tag is CheckResult.Warn);
        if (failed != _checksFailed)
        {
            _checksFailed = failed;
            if (!_accountHome) ShowChecks(failed);
        }
    }

    /// <summary>绑定首页、侧栏和当前凭据；身份变化时不保留上一个账户的输入。</summary>
    private void PresentAccount(bool reopenCredentials = false)
    {
        bool existing = _accounts.HasSession;
        bool blocked = _accounts.Problem != null;
        bool changed = _displayAccount != _accounts.Selected || !_displayProfiles.SequenceEqual(_accounts.Profiles) ||
            _displaySession != _accounts.Existing || _displayProblem != _accounts.Problem;
        if (!changed && !(existing && _drawerChild is AccountEditor)) return;
        if (reopenCredentials && !blocked && !existing && _drawerChild is (InlineCredentialEditor or AccountEditor))
        {
            // 只在用户主动选择后直接替换凭据页；外部身份变化一律退出编辑。
            try { OpenCredentialPage(SelectedStore.HasSavedCredentials()); }
            catch { LeaveDrawerPage(); throw; }
        }
        else if (_drawerChild is InlineCredentialEditor or AccountEditor || _drawerEntry == _startupInventoryRow)
            LeaveDrawerPage();
        if (_connection.Current is { } active && active.Target.Sid != _accounts.Selected.Sid ||
            _displayAccount != null && _displayAccount != _accounts.Selected)
        {
            if (_assistantChild.HasValue) _ = _assistant?.StopAsync();
            _assistantChild = null;
            RetireRequest();
            _homeFailure = null;
        }
        _displayAccount = _accounts.Selected;
        _displayProfiles = _accounts.Profiles;
        _displayProblem = _accounts.Problem;
        _displaySession = _accounts.Existing;
        if (_access != _accounts.Access || blocked) ApplyAccountBoundary(_accounts.Access);
        if (!blocked) LoadAccountPreferences();

        // 切换账户时状态图标、凭据操作和提示文字一起变化，只对最终状态重排一次。
        if (_accountHome)
        {
            RefreshCredentialCheck();
            _credentialsRow!.Enabled = !blocked;
            PresentHomeAccount();
            return;
        }
        var card = _loginDeck.Accounts;
        card.SuspendLayout();
        try
        {
            RefreshCredentialCheck();
            bool compact = !existing && _accounts.Profiles.Count > 1;
            _mainChoice.SetCompact(compact);
            _mainChoice.Present(existing ? blocked ? UiText.CannotConfirm : SelectedCaption : UiText.DesktopAccount + " · " + _accounts.Desktop.Name,
                existing ? blocked ? UiText.OwnerMismatch : UiText.ExistingChildData : UiText.DesktopData,
                existing ? null : !_accounts.Separate, readOnly: existing);
            for (int i = 0; i < _ownChoices.Length; i++)
            {
                var choice = _ownChoices[i];
                var profile = _accounts.Profiles.ElementAtOrDefault(i);
                choice.SetCompact(compact);
                choice.Tag = profile?.Account;
                choice.Visible = !existing && (i == 0 || profile != null);
                if (profile == null)
                {
                    choice.Present(UiText.CreateOwn, UiText.SeparateData, null, showInfo: true);
                    choice.Enabled = _accounts.CanCreate;
                }
                else
                {
                    choice.Present(UiText.OwnAccount + " · " + profile.Account.Name,
                        profile.Administrator == null ? UiText.LocalChanged : RoleLabel(profile) + " · " + UiText.SeparateData,
                        _accounts.Selected == profile.Account);
                    choice.Enabled = profile.Administrator.HasValue;
                }
            }
            _loginRow.Enabled = _credentialsRow!.Enabled = !blocked;
            _accountNotice.Text = _accounts.Problem ?? (!_access.DesktopAgent ? UiText.CrossUnavailable : "");
            _accountNotice.Visible = _accountNotice.Text.Length != 0;
        }
        finally { card.ResumeLayout(true); }
        _arrangeLogin?.Invoke();
    }

    /// <summary>根据本机组成员显示类型，核实失败时不推断权限。</summary>
    private static string RoleLabel(LocalProfile profile) => profile.Administrator switch
    {
        true => UiText.Administrator, false => UiText.StandardRole, null => UiText.CannotConfirm
    };

    /// <summary>在用户操作时实时读回 Windows 的状态，不能只依赖上一次定时刷新。</summary>
    private void RequireDisplayedAccount()
    {
        var displayed = _displayAccount ?? throw new InvalidOperationException(UiText.OwnerMismatch);
        var original = _displaySession;
        ReadAccounts();
        _accounts.Require(displayed, original);
    }

    /// <summary>读取原始主桌面和子会话状态。</summary>
    private void ReadAccounts() => _coordinator.Recheck();

    /// <summary>连接、恢复和检查凭据期间禁止切换身份。</summary>
    private void RequireIdle()
    {
        if (_remoteControl.Active || CurrentProgress != null || _credentialCheck.IsChecking || _changingStartupItems ||
            _previewPanel.PreviewControl.GetConnectionState() != RdpPreviewConnectionState.Disconnected)
            throw new InvalidOperationException(UiText.SessionBlocked);
        ReadAccounts();
        if (_accounts.HasSession) throw new InvalidOperationException(UiText.SessionBlocked);
    }

    /// <summary>选择已登记的账户；绝不自动注销现有子会话。</summary>
    private void SelectAccount(LoginAccount account)
    {
        bool fromCredentials = _drawerChild is InlineCredentialEditor;
        try
        {
            RequireIdle();
            if (fromCredentials && account == _displayAccount && _accounts.Selected == account && _accounts.Problem == null) return;
            _accounts.Select(account);
            if (fromCredentials)
            {
                ReadAccounts();
                _accounts.Require(account, null);
            }
            PresentAccount(reopenCredentials: fromCredentials);
            if (!fromCredentials) LeaveDrawerPage();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.ChildAccounts, ex); }
        RefreshSessionStatus();
    }

    /// <summary>凭据和账户管理使用同一组可选身份。仅在没有子会话时允许创建或切换。</summary>
    private SettingsList AccountOptions()
    {
        var list = new SettingsList();
        if (_accounts.HasSession)
        {
            _credentialSignOut = new SettingsActionRow(UiText.SignOutAction, _bodyFont, LogoffChildSession)
                { ForeColor = StatusErr, Enabled = _canLogoff };
            list.AddRow(_credentialSignOut);
            return list;
        }
        Add(_accounts.Desktop, UiText.DesktopAccount, true);
        foreach (var profile in _accounts.Profiles)
            Add(profile.Account, RoleLabel(profile), profile.Administrator.HasValue);
        if (_accounts.CanCreate)
            list.AddRow(new SettingsActionRow(UiText.CreateOwn, _bodyFont, (_, _) => EditAccount(true, true), true));
        if (_accounts.Separate && _accounts.Administrator is bool admin)
        {
            bool available = _accounts.CanAssign(!admin, _accounts.Selected);
            list.AddRow(new SettingsActionRow(available ? UiText.ChangeRole : UiText.RoleFull, _bodyFont,
                (_, _) => EditAccount(false, true), true) { Enabled = available });
        }
        return list;

        void Add(LoginAccount account, string label, bool available)
        {
            bool selected = account == _accounts.Selected && _accounts.Problem == null;
            var row = new SettingsActionRow(label + " · " + account.Name, _bodyFont, (_, _) => SelectAccount(account), selected: selected)
                { Enabled = available };
            if (selected) row.ForeColor = PaperFieldSurface.EditableInk;
            list.AddRow(row);
        }
    }

    /// <summary>只在确认原账户和文件影响后删除，回车、Esc 和关窗默认取消。</summary>
    internal static PaperDialog DeleteAccountDialog(LoginAccount account, bool administrator)
    {
        string body = string.Format(UiText.DeleteOwnDetails, account.Qualified, administrator ? UiText.Administrator : UiText.StandardRole);
        var dialog = new PaperDialog(Program.DisplayName, UiText.ConfirmDeleteOwn, body, width: 460);
        var delete = dialog.AddAction(UiText.DeleteOwnAction, DialogResult.OK, accent: true);
        delete.FaceColor = StatusErr;
        var cancel = dialog.AddAction(UiText.Cancel, DialogResult.Cancel);
        dialog.AcceptButton = dialog.CancelButton = cancel;
        dialog.ActiveControl = cancel;
        return dialog;
    }

    /// <summary>确认期间可能发生登录或账户变化，必须回到原凭据页并再次核实。</summary>
    private async void DeleteAccount(LoginAccount target, bool administrator)
    {
        if (_drawerChild is not InlineCredentialEditor editor) return;
        editor.MaskPassword();
        try
        {
            RequireIdle();
            _accounts.Require(target, null);
            if (!_accounts.Separate || _accounts.Administrator != administrator)
                throw new InvalidOperationException(UiText.LocalChanged);
            if (_administrator != true) throw new InvalidOperationException(UiText.LocalAdminRequired);
            using var dialog = DeleteAccountDialog(target, administrator);
            if (_showAccountDialog(dialog) != DialogResult.OK || editor.IsDisposed || editor != _drawerChild) return;
            RequireIdle();
            Enabled = false;
            string? warning;
            try { warning = await _accounts.DeleteConfirmedAsync(target, administrator, _vault, _sessionInspector); }
            finally { if (!IsDisposed && !Disposing) Enabled = true; }
            if (IsDisposed || Disposing) return;
            if (_accountHome) ForgetWallpaper(target.Sid);
            ReadAccounts();
            AppendLog(UiText.LocalDeleted);
            if (_accountHome) GoHome(HomePage.Desktop);
            PresentAccount(reopenCredentials: !_accountHome);
            RefreshSessionStatus();
            if (warning != null) ShowError(UiText.DeleteOwn, new InvalidOperationException(warning));
        }
        catch (Exception ex) when (IsDisplayable(ex) || AccountCleanup.Recoverable(ex))
        {
            if (IsDisposed || Disposing) return;
            RefreshSessionStatus();
            ShowError(UiText.DeleteOwn, ex);
        }
    }

    /// <summary>创建或变更时展示真实授权范围，不借用其他管理员身份。</summary>
    private void EditAccount(bool creating, bool fromCredentials = false)
    {
        try
        {
            RequireIdle();
            var target = _accounts.Selected;
            _accounts.Require(target, null);
            if (creating ? !_accounts.CanCreate : !_accounts.Separate || _accounts.Administrator is not bool admin ||
                !_accounts.CanAssign(!admin, target)) throw new InvalidOperationException(UiText.RoleOccupied);
            _editorFromCredentials = fromCredentials;
            if (!fromCredentials) _credentialsFromHome = true;
            if (!_accountHome && !_drawerOpen) SetDrawerOpen(true, animate: false);
            string title = creating ? UiText.CreateOwn : UiText.ChangeRole;
            var editor = new AccountEditor(_bodyFont, _labelFont, _sectionFont, _drawerArrowFont,
                creating ? null : target.Name, creating ? null : _accounts.Administrator, _accounts.NameError,
                (body, action) =>
                {
                    using var dialog = AccountEditor.ConfirmationDialog(title, body, action);
                    return _showAccountDialog(dialog) == DialogResult.OK;
                },
                (admin, credentials, save, allow) => ApplyAccount(target, admin, credentials, save, allow),
                creating ? _accounts.Profiles.SingleOrDefault() : null);
            ShowDrawerPage(_credentialsRow!, editor);
            if (!_accountHome)
            {
                _drawerTitle!.Text = title;
                _accountHelp!.Visible = creating;
            }
            BindBackgroundClicks(editor);
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.ChildAccounts, ex); }
    }

    /// <summary>分开处理创建、授权、偏好和凭据写入。失败后回读现状，避免重试创建。</summary>
    private void ApplyAccount(LoginAccount target, bool admin, WindowsChildSessionCredentials? credentials, bool save, bool allow)
    {
        string? warning = null;
        try
        {
            RequireIdle();
            _accounts.Require(target, null);
            if (_administrator != true) throw new InvalidOperationException(UiText.LocalAdminRequired);
            if (credentials == null) _accounts.ChangeRole(target, admin);
            else
            {
                var created = _accounts.Create(credentials.UserName, admin, credentials);
                if (!admin && allow)
                {
                    try { RequireRemoteLogon(created, null).SetRemoteLogon(created, null, true); }
                    catch (Exception ex) when (IsDisplayable(ex)) { warning = UiText.RemoteLogonCreated + "\n\n" + ex.Message; }
                }
                // 先复制创建时的默认值，后续凭据保存失败也保留这个账户的独立配置。
                LoadAccountPreferences();
                if (save)
                {
                    try
                    {
                        ReadAccounts();
                        _accounts.Require(created, null);
                        _vault.Save(_accounts, credentials);
                    }
                    catch (Exception ex) when (IsDisplayable(ex))
                    {
                        // Windows 账户已经创建成功。回到该账户的凭据页补填，不能再提交一次创建。
                        ReadAccounts();
                        _accounts.Require(created, null);
                        RefreshWorkspaceAfterAccountChanged();
                        PresentAccount();
                        PromptForLogin(UiText.LocalSaveFailed, missing: !_homeSaved, ex);
                        RefreshSessionStatus();
                        return;
                    }
                }
            }
            RefreshWorkspaceAfterAccountChanged();
            if (_accountHome) GoHome(HomePage.Desktop);
            else if (!_editorFromCredentials) NavigateBack();
            PresentAccount(reopenCredentials: _editorFromCredentials);
            RefreshSessionStatus();
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            RefreshSessionStatus();
            ShowError(UiText.ChildAccounts, ex);
        }
        finally
        {
            if (warning != null && !IsDisposed && !Disposing) _showError(UiText.RemoteLogon, warning);
        }
    }

    /// <summary>只暂停同账户能力，不改用户保存的主桌面偏好。</summary>
    private void ApplyAccountBoundary(AccountAccess access)
    {
        _access = access;
        bool restricted = !access.DesktopAgent;
        if (restricted)
        {
            _gameMouse.Stop();
            _recovery.Cancel();
            CancelRemoteControl();
            if (_assistantChild.HasValue) _ = _assistant?.StopAsync();
            _assistantChild = null;
        }
        _sharing.SetClipboardBlocked(!AccountInputAvailable);
        if (_startupInventoryRow != null) _startupInventoryRow.Enabled = _accountHome || !restricted && _administrator == true;
        if (_boundaryNotice != null) _boundaryNotice.Visible = restricted;
        ApplyRecoveryPrivilege(!restricted && _administrator == true);
        ApplyRemoteControlPrivilege();
        ApplyToDeskPrivilege();
        RefreshAssistantSettings();
    }

    private SettingsCaption? _boundaryNotice;

    /// <summary>只有原账户、原子会话、同一主桌面都可核实时才执行注销。</summary>
    private void SignOutVerified(LoginAccount account, SessionId session)
    {
        _coordinator.SignOut(account, session);
        _pendingWatchRecovery = false;
    }
}
