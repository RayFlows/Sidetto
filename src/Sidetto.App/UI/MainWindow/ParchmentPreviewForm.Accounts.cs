// 文件职责：首页显示当前登录身份，切换前核实是否已有子会话；独立账户只启用已隔离的功能。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly SessionAccounts _accounts;
    private AccountChoice _mainChoice = null!, _ownChoice = null!;
    private SettingsActionRow _accountsRow = null!, _loginRow = null!;
    private SettingsCaption _accountNotice = null!;
    private PaperInfoButton? _accountHelp;
    private PaperCommandButton _checkSummary = null!;
    private TableLayoutPanel _checkRows = null!;
    private bool _checksExpanded, _checksFailed, _updatingChecks;
    private Action? _arrangeLogin;
    private LoginAccount? _connectingAccount;
    private SessionId? _expectedSession;
    private LoginAccount? _displayAccount, _displayOwn;
    private SessionId? _displaySession;
    private bool? _displayAdmin;
    private string? _displayProblem;
    private bool _restricted;
    private LoginEntry SelectedStore => _vault.For(_accounts);
    private string SelectedCaption => (_accounts.Separate ? UiText.OwnAccount : UiText.DesktopAccount) + " · " + _accounts.Selected.Name;

    /// <summary>说明按钮只打开原有的纸面提示，不冒泡到创建入口。</summary>
    private PaperInfoButton AccountHelp() => new(_drawerArrowFont, _labelFont, UiText.OwnAccount,
        UiText.SeparateInfo, footer: UiText.SeparateLimits);

    /// <summary>保留原检查结果和修复按钮，正常时只展示摘要。</summary>
    private void BuildAccountHome(TableLayoutPanel card)
    {
        _checkSummary = new PaperCommandButton
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.None,
            Font = _bodyFont, ForeColor = PaperFieldSurface.EditableInk
        };
        _checkSummary.Click += (_, _) => ShowChecks(!_checksExpanded);
        DrawerMetrics.Bind(_checkSummary, () =>
        {
            _checkSummary.MinimumSize = new Size(0, DrawerMetrics.RowHeight(_checkSummary, 36));
            _checkSummary.Padding = DrawerMetrics.Space(_checkSummary, 10, 0, 30, 0);
        });
        DrawerMetrics.Margin(_checkSummary, 0, 0, 0, 12);
        _mainChoice = new(_sectionFont, _labelFont, _drawerArrowFont, "\uE7F4", (_, _) =>
        {
            if (_accounts.HasSession) ShowAccounts();
            else SelectAccount(_accounts.Desktop);
        });
        _ownChoice = new(_sectionFont, _labelFont, _drawerArrowFont, "\uE77B", (_, _) =>
        {
            if (_accounts.Own == null) EditAccount(true);
            else SelectAccount(_accounts.Own);
        }, AccountHelp());
        _loginRow = new SettingsActionRow(UiText.Credentials, _bodyFont, ManageCredentials, true)
            { Anchor = AnchorStyles.Left | AnchorStyles.Right };
        DrawerMetrics.Margin(_loginRow, 0, 12, 0, 0);
        _accountNotice = SettingsCaption.Footnote("", _labelFont);
        card.Controls.Add(_checkSummary, 0, 1);
        card.Controls.Add(_mainChoice, 0, 3);
        card.Controls.Add(_ownChoice, 0, 4);
        card.Controls.Add(_loginRow, 0, 5);
        card.Controls.Add(_accountNotice, 0, 6);
        ShowChecks(false);
    }

    /// <summary>隐藏整行，包括包含修复按钮的单元格，保留按钮自身的可见状态。</summary>
    private void ShowChecks(bool expanded)
    {
        var card = _checkSummary.Parent!;
        _updatingChecks = true;
        card.SuspendLayout();
        try
        {
            _checksExpanded = expanded;
            _checkRows.Visible = expanded;
            _checkSummary.Text = _checksFailed ? UiText.ChecksReview : "✓  " + UiText.ChecksPassed;
            _checkSummary.SetExpanded(expanded);
            _arrangeLogin?.Invoke();
        }
        finally
        {
            _updatingChecks = false;
            card.ResumeLayout(true);
        }
    }

    /// <summary>新问题出现时自动展开，轮询不会反复覆盖手动折叠。</summary>
    private void UpdateChecks()
    {
        bool failed = new[] { _privilegeIcon, _checkCapabilityIcon, _checkRdpIcon, _checkParentIcon, _checkCredentialIcon }
            .Any(x => x?.Text is "✗" or "◐") || _accounts.Problem != null;
        if (failed != _checksFailed)
        {
            _checksFailed = failed;
            ShowChecks(failed);
        }
    }

    /// <summary>绑定首页、侧栏和当前凭据；身份变化时不保留上一个账户的输入。</summary>
    private void PresentAccount(bool reopenCredentials = false)
    {
        bool existing = _accounts.HasSession;
        bool blocked = _accounts.Problem != null;
        bool changed = _displayAccount != _accounts.Selected || _displayOwn != _accounts.Own ||
            _displaySession != _accounts.Existing || _displayAdmin != _accounts.Administrator || _displayProblem != _accounts.Problem;
        if (!changed && !(existing && _drawerChild is AccountEditor)) return;
        if (reopenCredentials && !blocked && !existing && _drawerChild is InlineCredentialEditor)
        {
            // 只在用户主动选择后直接替换凭据页；外部身份变化一律退出编辑。
            try { OpenCredentialPage(SelectedStore.HasSavedCredentials()); }
            catch { LeaveDrawerPage(); throw; }
        }
        else if (_drawerChild is InlineCredentialEditor or AccountEditor || _drawerEntry == _accountsRow || _drawerEntry == _startupInventoryRow)
            LeaveDrawerPage();
        _displayAccount = _accounts.Selected;
        _displayOwn = _accounts.Own;
        _displayAdmin = _accounts.Administrator;
        _displayProblem = _accounts.Problem;
        _displaySession = _accounts.Existing;
        if (_restricted != _accounts.UnsafeTarget) ApplyAccountBoundary(_accounts.UnsafeTarget);

        // 切换账户时状态图标、凭据操作和提示文字一起变化，只对最终状态重排一次。
        var card = _checkRows.Parent!;
        card.SuspendLayout();
        try
        {
            RefreshCredentialCheck();
            _mainChoice.Present(existing ? blocked ? UiText.CannotConfirm : SelectedCaption : UiText.DesktopAccount + " · " + _accounts.Desktop.Name,
                existing ? blocked ? UiText.OwnerMismatch : UiText.ExistingChildData : UiText.DesktopData, existing || !_accounts.Separate);
            _ownChoice.Visible = !existing;
            _ownChoice.Present(_accounts.Own == null ? UiText.CreateOwn : UiText.OwnAccount + " · " + _accounts.Own.Name,
                _accounts.Own == null ? UiText.SeparateData : _accounts.Administrator == null ? UiText.LocalChanged : RoleLabel + " · " + UiText.SeparateData,
                _accounts.Separate, _accounts.Own == null);
            _ownChoice.Enabled = !blocked && (_accounts.Own == null || _accounts.Administrator.HasValue);
            _loginRow.Enabled = _credentialsRow!.Enabled = !blocked;
            _accountNotice.Text = _accounts.Problem ?? (_restricted ? UiText.CrossUnavailable : "");
            _accountNotice.Visible = _accountNotice.Text.Length != 0;
        }
        finally { card.ResumeLayout(true); }
    }

    private string RoleLabel => _accounts.Administrator == true ? UiText.Administrator : UiText.StandardRole;

    /// <summary>在用户操作时实时读回 Windows 的状态，不能只依赖上一次定时刷新。</summary>
    private void RequireDisplayedAccount()
    {
        var displayed = _displayAccount ?? throw new InvalidOperationException(UiText.OwnerMismatch);
        var original = _displaySession;
        ReadAccounts();
        _accounts.Require(displayed, original);
    }

    /// <summary>读取原始主桌面和子会话状态。</summary>
    private void ReadAccounts() => _accounts.Refresh(_sessionInspector.GetCurrentSession(), _sessionInspector.TryGetChildSession());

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
        Add(_accounts.Desktop, UiText.DesktopAccount, true);
        if (_accounts.Own is { } own) Add(own, UiText.OwnAccount, _accounts.Administrator.HasValue);
        else list.AddRow(new SettingsActionRow(UiText.CreateOwn, _bodyFont, (_, _) => EditAccount(true), true)
            { ForeColor = PaperFieldSurface.EditableInk, Enabled = _accounts.Problem == null });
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

    /// <summary>已有会话只显示所属身份、凭据和显式注销入口。</summary>
    private void ShowAccounts()
    {
        if (!_drawerOpen) SetDrawerOpen(true, animate: false);
        OpenPreferencePage(_accountsRow, stack =>
        {
            var list = _accounts.HasSession ? new SettingsList() : AccountOptions();
            stack.Controls.Add(SectionHeading(_accounts.Problem == null ? SelectedCaption : UiText.ChildAccounts, true));
            if (_accounts.HasSession)
            {
                stack.Controls.Add(SettingsCaption.Footnote(_accounts.Problem ?? UiText.SessionRetained, _labelFont));
                if (_accounts.Problem == null)
                    list.AddRow(new SettingsActionRow(UiText.SignOutAction, _bodyFont, LogoffChildSession)
                        { ForeColor = StatusErr, Enabled = _canLogoff });
            }
            else if (_accounts.Separate && _accounts.Problem == null)
                list.AddRow(new SettingsActionRow(UiText.ChooseRole + " · " + RoleLabel, _bodyFont, (_, _) => EditAccount(false), true));
            if (_accounts.Problem == null) list.AddRow(new SettingsActionRow(UiText.Credentials, _bodyFont, ManageCredentials, true));
            stack.Controls.Add(list);
            if (_restricted) stack.Controls.Add(SettingsCaption.Footnote(_accounts.Problem ?? UiText.CrossUnavailable, _labelFont));
        });
    }

    /// <summary>创建或变更时展示真实授权范围，不借用其他管理员身份。</summary>
    private void EditAccount(bool creating)
    {
        try
        {
            RequireIdle();
            var target = _accounts.Selected;
            _accounts.Require(target, null);
            if (creating != (_accounts.Own == null) || !creating && !_accounts.Separate)
                throw new InvalidOperationException(UiText.LocalChanged);
            if (!_drawerOpen) SetDrawerOpen(true, animate: false);
            bool fromCredentials = _drawerChild is InlineCredentialEditor;
            string title = creating ? UiText.CreateOwn : UiText.ChangeRole;
            var editor = new AccountEditor(_bodyFont, _labelFont, _sectionFont, _drawerArrowFont,
                creating ? null : target.Name, creating ? null : _accounts.Administrator, _accounts.NameError,
                (body, action) => PaperDialog.Confirm(this, title, body, action),
                (admin, credentials, save) => ApplyAccount(target, admin, credentials, save));
            ShowDrawerPage(fromCredentials ? _credentialsRow! : _accountsRow, editor);
            _drawerTitle!.Text = title;
            _accountHelp!.Visible = creating;
            BindBackgroundClicks(editor);
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.ChildAccounts, ex); }
    }

    /// <summary>分开处理创建、授权、偏好和凭据写入。失败后回读现状，避免重试创建。</summary>
    private void ApplyAccount(LoginAccount target, bool admin, WindowsChildSessionCredentials? credentials, bool save)
    {
        try
        {
            RequireIdle();
            _accounts.Require(target, null);
            if (_administrator != true) throw new InvalidOperationException(UiText.LocalAdminRequired);
            if (credentials == null) _accounts.ChangeRole(target, admin);
            else
            {
                var created = _accounts.Create(credentials.UserName, admin, credentials);
                if (save)
                {
                    try
                    {
                        ReadAccounts();
                        _accounts.Require(created, null);
                        SelectedStore.Save(credentials);
                    }
                    catch (Exception ex) when (IsDisplayable(ex)) { throw new InvalidOperationException(UiText.LocalSaveFailed); }
                }
            }
            bool fromCredentials = _drawerEntry == _credentialsRow;
            LeaveDrawerPage();
            RefreshSessionStatus();
            if (fromCredentials) ManageCredentials(this, EventArgs.Empty);
            else ShowAccounts();
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            RefreshSessionStatus();
            if (credentials != null && _accounts.Own != null) LeaveDrawerPage();
            ShowError(UiText.ChildAccounts, ex);
        }
    }

    /// <summary>只暂停同账户能力，不改用户保存的主桌面偏好。</summary>
    private void ApplyAccountBoundary(bool restricted)
    {
        _restricted = restricted;
        if (restricted)
        {
            _gameMouse.Stop();
            _recovery.Cancel();
            CancelRemoteControl();
            if (_assistantChild.HasValue) _ = _assistant?.StopAsync();
            _assistantChild = null;
        }
        _sharing.SetSeparate(restricted);
        if (_startupInventoryRow != null) _startupInventoryRow.Enabled = !restricted && _administrator == true;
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
        ReadAccounts();
        _accounts.Require(account, session);
        _sessionTerminator.LogoffCurrentChildSession(session);
    }
}
