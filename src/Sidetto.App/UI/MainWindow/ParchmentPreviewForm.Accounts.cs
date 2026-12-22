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
    private Button _checkSummary = null!;
    private Control[] _checkRows = [];
    private bool _checksExpanded, _checksFailed;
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
        _checkRows = card.Controls.Cast<Control>().Where(x => card.GetRow(x) is >= 2 and <= 9).ToArray();
        _checkSummary = MakePaperCommand(UiText.ChecksReview, (_, _) => ShowChecks(!_checksExpanded));
        _checkSummary.AutoSize = true;
        _checkSummary.Anchor = AnchorStyles.None;
        _checkSummary.ForeColor = PaperFieldSurface.EditableInk;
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
        Add(_checkSummary, 1);
        Add(_mainChoice, 10);
        Add(_ownChoice, 11);
        Add(_loginRow, 12);
        Add(_accountNotice, 13);
        ShowChecks(false);

        void Add(Control control, int row)
        {
            card.Controls.Add(control, 0, row);
            card.SetColumnSpan(control, 3);
        }
    }

    /// <summary>隐藏整行，包括包含修复按钮的单元格，保留按钮自身的可见状态。</summary>
    private void ShowChecks(bool expanded)
    {
        _checksExpanded = expanded;
        foreach (var control in _checkRows) control.Visible = expanded;
        _checkSummary.Text = (_checksFailed ? UiText.ChecksReview : "✓  " + UiText.ChecksPassed) + (expanded ? "  ⌃" : "  ⌄");
        _arrangeLogin?.Invoke();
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
    private void PresentAccount()
    {
        bool existing = _accounts.HasSession;
        bool blocked = _accounts.Problem != null;
        bool changed = _displayAccount != _accounts.Selected || _displayOwn != _accounts.Own ||
            _displaySession != _accounts.Existing || _displayAdmin != _accounts.Administrator || _displayProblem != _accounts.Problem;
        if (changed || existing && _drawerChild is AccountEditor)
        {
            if (_drawerChild is InlineCredentialEditor or AccountEditor || _drawerEntry == _accountsRow || _drawerEntry == _startupInventoryRow) LeaveDrawerPage();
            _displayAccount = _accounts.Selected;
            _displayOwn = _accounts.Own;
            _displayAdmin = _accounts.Administrator;
            _displayProblem = _accounts.Problem;
            _displaySession = _accounts.Existing;
            if (_restricted != _accounts.UnsafeTarget) ApplyAccountBoundary(_accounts.UnsafeTarget);
            RefreshCredentialCheck();
        }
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
        try
        {
            RequireIdle();
            LeaveDrawerPage();
            _accounts.Select(account);
            PresentAccount();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.ChildAccounts, ex); }
        RefreshSessionStatus();
    }

    /// <summary>已有会话只显示所属身份、凭据和显式注销入口。</summary>
    private void ShowAccounts()
    {
        if (!_drawerOpen) SetDrawerOpen(true, animate: false);
        OpenPreferencePage(_accountsRow, stack =>
        {
            var list = new SettingsList();
            stack.Controls.Add(SectionHeading(_accounts.Problem == null ? SelectedCaption : UiText.ChildAccounts, true));
            if (_accounts.HasSession)
            {
                stack.Controls.Add(SettingsCaption.Footnote(_accounts.Problem ?? UiText.SessionRetained, _labelFont));
                if (_accounts.Problem == null)
                    list.AddRow(new SettingsActionRow(UiText.SignOutAction, _bodyFont, LogoffChildSession)
                        { ForeColor = StatusErr, Enabled = _canLogoff });
            }
            else
            {
                list.AddRow(new SettingsActionRow(UiText.DesktopAccount + " · " + _accounts.Desktop.Name, _bodyFont,
                    (_, _) => SelectAccount(_accounts.Desktop)));
                if (_accounts.Own is { } own)
                {
                    list.AddRow(new SettingsActionRow(UiText.OwnAccount + " · " + own.Name, _bodyFont,
                        (_, _) => SelectAccount(own)) { Enabled = _accounts.Administrator.HasValue });
                    if (_accounts.Separate && _accounts.Problem == null)
                        list.AddRow(new SettingsActionRow(UiText.ChooseRole + " · " + RoleLabel, _bodyFont, (_, _) => EditAccount(false), true));
                }
                else list.AddRow(new SettingsActionRow(UiText.CreateOwn, _bodyFont, (_, _) => EditAccount(true), true));
            }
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
            LeaveDrawerPage();
            string title = creating ? UiText.CreateOwn : UiText.ChangeRole;
            var editor = new AccountEditor(_bodyFont, _labelFont, _sectionFont, _drawerArrowFont,
                creating ? null : target.Name, creating ? null : _accounts.Administrator, _accounts.NameError,
                (body, action) => PaperDialog.Confirm(this, title, body, action),
                (admin, credentials, save) => ApplyAccount(target, admin, credentials, save));
            ShowDrawerPage(_accountsRow, editor);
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
            LeaveDrawerPage();
            RefreshSessionStatus();
            ShowAccounts();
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
