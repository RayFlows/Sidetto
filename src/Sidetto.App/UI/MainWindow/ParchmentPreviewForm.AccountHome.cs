// 文件职责：账户首页的导航和布局。首页只覆盖同一窗口的 RDP 控件，不创建第二条连接。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private enum HomePage { Desktop, Display, Input, Credentials, Startup, Assistant, Manage, Checks, Create, Role, Workspace, Log, General, Preference }
    private readonly bool _accountHome;
    private HomePage _homePage, _homeBack;
    private bool _homeSaved, _homeAttempt, _homeLive, _homeLayoutBusy;
    private string? _homeFailure;
    private Panel _shell = null!, _rail = null!, _homeBody = null!, _desk = null!;
    private Label _homeTitle = null!, _homeSubtitle = null!, _availability = null!, _railHeading = null!;
    private Button _previous = null!, _endConnection = null!;
    private Button? _detailsButton;
    private HomeLink _checksLink = null!, _createLink = null!, _workLink = null!, _logLink = null!, _generalLink = null!;
    private HomeLink _desktopTab = null!, _optionsTab = null!;
    private readonly List<HomeLink> _accountLinks = [];
    private readonly Dictionary<HomePage, HomeLink> _tabs = [];
    private readonly Dictionary<HomePage, Control> _homePages = [];
    private SessionTile _tile = null!;
    private bool IsAccountPage => _homePage <= HomePage.Manage;
    private bool OnHome => _accountHome && !_showingPreview;
    private bool _showingPreview;

    /// <summary>以客户端自身的纸面、字体和按钮组装桌面页。侧栏与内容区各自布局。</summary>
    private Panel BuildAccountShell()
    {
        var paper = new PaperSurface { Dock = DockStyle.Fill, Name = "AccountHome" };
        _shell = paper;
        paper.SuspendLayout();
        _rail = new Panel { BackColor = SettingsPlacement.WingPaper, Name = "HomeRail" };
        _railHeading = Caption(UiText.LoginAccounts, _labelFont, TextMuted);
        _rail.Controls.Add(_railHeading);
        _checksLink = Link(UiText.HomeChecks, "\uE9D5", (_, _) => GoHome(HomePage.Checks));
        for (int i = 0; i <= LocalProfile.Limit; i++)
            _accountLinks.Add(Link("", "\uE7F4", ChooseHomeAccount));
        _createLink = Link(UiText.HomeAdd, "\uE710", (_, _) =>
        {
            if (_accounts.CanCreate) EditAccount(true);
            else PaperDialog.Tell(this, UiText.HomeAdd, _accounts.Problem ?? (_accounts.HasSession ? UiText.SessionBlocked : UiText.HomeFull));
        });
        _workLink = Link(UiText.Workspace, "\uE8B7", OpenWorkspacePage);
        _logLink = Link(UiText.ActivityLog, "\uE8A5", (_, _) => GoHome(HomePage.Log));
        _generalLink = Link(UiText.HomeGeneral, "\uE713", (_, _) => GoHome(HomePage.General));
        _rail.Paint += (_, e) =>
        {
            int D(int n) => _rail.LogicalToDeviceUnits(n);
            using var rule = new Pen(Color.FromArgb(222, 209, 185));
            foreach (int y in new[] { _workLink.Top - D(19), _generalLink.Top - D(8) })
                e.Graphics.DrawLine(rule, D(21), y, _rail.Width - D(21), y);
        };
        _homeTitle = Caption("", _titleFont, TextOnLight);
        _homeSubtitle = Caption("", _bodyFont, TextMuted);
        _availability = Caption("", _bodyFont, PaperFieldSurface.EditableInk);
        _availability.TextAlign = ContentAlignment.MiddleRight;
        _previous = new PaperCommandButton { Text = "\uE72B", Font = _drawerArrowFont, AccessibleName = UiText.HomeBack,
            Circular = true, ForeColor = TextMuted };
        _previous.Click += (_, _) => NavigateBack();
        _desktopTab = new(UiText.HomeDesktop, _sectionFont, _drawerArrowFont, _labelFont, "", (_, _) => GoHome(HomePage.Desktop), HomeLink.Style.Tab);
        _optionsTab = new(UiText.HomeSettings, _bodyFont, _drawerArrowFont, _labelFont, "", (_, _) => GoHome(HomePage.Display), HomeLink.Style.Tab);
        _homeBody = new Panel { BackColor = Color.Transparent, Name = "PageContent" };
        paper.Controls.AddRange([_rail, _homeTitle, _homeSubtitle, _availability, _previous, _desktopTab, _optionsTab, _homeBody]);
        foreach (var (page, title) in new[] { (HomePage.Display, UiText.DisplayAudio), (HomePage.Input, UiText.HomeInput),
            (HomePage.Credentials, UiText.Credentials), (HomePage.Startup, UiText.HomeStartup),
            (HomePage.Assistant, UiText.HomeAssistant), (HomePage.Manage, UiText.HomeManage) })
        {
            var tab = new HomeLink(title, _bodyFont, _drawerArrowFont, _labelFont, "", (_, _) => GoHome(page), HomeLink.Style.Section);
            _tabs.Add(page, tab);
            paper.Controls.Add(tab);
        }
        _desk = new Panel { BackColor = Color.Transparent };
        _tile = new SessionTile(_bodyFont, _labelFont, _drawerArrowFont, EnterFromTile, (_, _) => ResumeDesktop(true));
        _connectButton = _tile;
        _endConnection = MakePaperCommand(UiText.Disconnect, DisconnectPreview);
        _homeSignOut = MakePaperCommand(UiText.SignOutChild, LogoffChildSession);
        _homeSignOut.ForeColor = StatusErr;
        ((PaperCommandButton)_homeSignOut).FaceColor = Color.FromArgb(241, 223, 211);
        ((PaperCommandButton)_endConnection).FaceColor = PaperFieldSurface.Hover;
        _accountNotice = new SettingsCaption { Font = _labelFont, ForeColor = TextMuted };
        _desk.Controls.AddRange([_tile, _endConnection, _homeSignOut, _accountNotice]);
        RegisterHomePage(HomePage.Desktop, _desk);
        BuildCheckRows(paper);
        var checks = new PaperScrollPage();
        checks.SetPageContent(_checkRows);
        foreach (Control cell in _checkRows.Controls)
        {
            if (_checkRows.GetColumn(cell) == 1)
                DrawerMetrics.Bind(cell, () => cell.MinimumSize = new Size(0, cell.LogicalToDeviceUnits(44)));
            DrawerMetrics.Margin(cell, 5, 0, 5, 0);
        }
        RegisterHomePage(HomePage.Checks, checks);
        BuildHomeOptions();
        BuildHomeLog();
        paper.SizeChanged += (_, _) => ArrangeHome();
        paper.DpiChangedAfterParent += (_, _) => ArrangeHome();
        paper.VisibleChanged += (_, _) => ArrangeHome();
        paper.ResumeLayout(false);
        GoHome(HomePage.Desktop);
        return paper;

        HomeLink Link(string text, string symbol, EventHandler click)
        {
            var link = new HomeLink(text, _bodyFont, _drawerArrowFont, _labelFont, symbol, click);
            _rail.Controls.Add(link);
            return link;
        }
        static Label Caption(string text, Font font, Color color) => new() { Text = text, Font = font,
            AutoEllipsis = true, UseMnemonic = false, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent, Margin = Padding.Empty };
    }

    /// <summary>常用页面长期保留。含密码、启动项和实时状态的子页在离开时单独释放。</summary>
    private void RegisterHomePage(HomePage id, Control view)
    {
        view.Dock = DockStyle.Fill;
        view.Visible = false;
        _homePages.Add(id, view);
        _homeBody.Controls.Add(view);
    }

    /// <summary>按 228 像素侧栏、760 像素正文和 16:9 入口布局；英文分类允许换行。</summary>
    private void ArrangeHome()
    {
        if (_homeLayoutBusy || _shell == null || _shell.IsDisposed || _shell.Width < 1 || _tile == null) return;
        _homeLayoutBusy = true;
        try
        {
            int D(int n) => _shell.LogicalToDeviceUnits(n);
            int TextWidth(Control b) => TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int rail = D(228), h = _shell.Height, y = D(14);
            _rail.SetBounds(0, 0, rail, h);
            void Place(HomeLink item)
            {
                item.SetBounds(D(5), y, rail - D(14), D(36));
                y += D(36);
            }
            Place(_checksLink);
            _railHeading.SetBounds(D(21), y + D(20), rail - D(40), D(21));
            y += D(46);
            foreach (var link in _accountLinks) if (link.Tag != null) Place(link);
            Place(_createLink);
            y += D(37);
            Place(_workLink);
            Place(_logLink);
            y = Math.Max(y + D(15), h - D(41));
            Place(_generalLink);
            _rail.Invalidate();
            int width = Math.Clamp(_shell.Width - rail - D(64), 1, D(760));
            int x = rail + (_shell.Width - rail - width) / 2;
            int title = x + (_homePage is HomePage.Preference or HomePage.Role or HomePage.Create ? D(40) : 0);
            int badgeWidth = IsAccountPage ? TextWidth(_availability) + D(14) : 0;
            _previous.SetBounds(x, D(28), D(34), D(34));
            _homeTitle.SetBounds(title, D(28), Math.Max(1, width + x - title - badgeWidth), D(35));
            _homeSubtitle.SetBounds(title, D(67), Math.Max(1, width + x - title), D(25));
            _availability.SetBounds(x + width - badgeWidth, D(28), badgeWidth, D(35));
            y = D(_homeSubtitle.Text.Length > 0 ? 108 : 88);
            if (IsAccountPage)
            {
                _desktopTab.SetBounds(x, y, TextWidth(_desktopTab) + D(8), D(34));
                _optionsTab.SetBounds(_desktopTab.Right + D(22), y, TextWidth(_optionsTab) + D(8), D(34));
                y += D(55);
                if (_homePage != HomePage.Desktop)
                {
                    int left = x;
                    foreach (var (page, tab) in _tabs)
                    {
                        if (page == HomePage.Manage && !_accounts.Separate) continue;
                        int size = TextWidth(tab) + D(20);
                        if (left + size > x + width) { left = x; y += D(36); }
                        tab.SetBounds(left, y, size, D(33));
                        left += size + D(3);
                    }
                    y += D(47);
                }
            }
            _homeBody.SetBounds(x, y, width, Math.Max(1, h - y - D(18)));
            bool retained = _displaySession.HasValue || _homeLive;
            y = retained ? D(48) : 0;
            _endConnection.SetBounds(0, 0, TextWidth(_endConnection) + D(34), D(36));
            _homeSignOut.SetBounds(_homeLive ? _endConnection.Right + D(10) : 0, 0, TextWidth(_homeSignOut) + D(34), D(36));
            int limit = Math.Min(h - D(retained ? 292 : 248), _homeBody.Height - y - D(_homeLive ? 0 : 50));
            _tile.SetBounds(0, y, width, Math.Max(1, Math.Min(width * 9 / 16, limit)));
            _accountNotice.SetBounds(0, _tile.Bottom + D(10), width, Math.Clamp(_homeBody.Height - _tile.Bottom - D(10), 0, D(36)));
        }
        finally { _homeLayoutBusy = false; }
    }

    /// <summary>登录身份按 SID 刷新。保留会话期间，其他账户的按钮只解释如何换用账户。</summary>
    private void ChooseHomeAccount(object? sender, EventArgs e)
    {
        if (sender is not HomeLink { Tag: LoginAccount target }) return;
        if (target != _accounts.Selected || _accounts.Problem != null)
        {
            if (_accounts.HasSession || _keepPreviewRunning)
            {
                PaperDialog.Tell(this, UiText.LoginAccounts, _accounts.Problem ?? string.Format(UiText.HomeInUse, _accounts.Selected.Name));
                return;
            }
            GoHome(HomePage.Desktop);
            SelectAccount(target);
        }
        GoHome(HomePage.Desktop);
    }

    /// <summary>重新绑定前释放上个账户的编辑器，避免把旧页面的操作应用给另一个身份。</summary>
    private void PresentHomeAccount()
    {
        _homeFailure = null;
        for (int i = 0; i < _accountLinks.Count; i++)
        {
            var link = _accountLinks[i];
            var profile = i == 0 ? null : _accounts.Profiles.ElementAtOrDefault(i - 1);
            var account = i == 0 ? _accounts.Desktop : profile?.Account;
            link.Visible = account != null;
            link.Tag = account;
            link.Text = i == 0 ? UiText.DesktopAccount : account?.Name ?? "";
            link.Enabled = i == 0 || profile?.Administrator != null;
            link.Mark(false, glyph: i == 0 ? "\uE7F4" : profile?.Administrator == true ? "\uEA18" : "\uE77B");
        }
        if (_homePage is HomePage.Manage or HomePage.Assistant or HomePage.Role or HomePage.Credentials or HomePage.Create or HomePage.Startup)
            GoHome(HomePage.Desktop);
        else UpdateHomeHeader();
    }

    /// <summary>固定入口直接切页；编辑器和偏好详情通过同一个宿主装载，避免重新创建 RDP。</summary>
    private void GoHome(HomePage page)
    {
        if (_shell == null || _shell.IsDisposed) return;
        if (page == _homePage && _drawerChild != null) return;
        if (page == HomePage.Credentials) { ManageCredentials(_credentialsRow, EventArgs.Empty); return; }
        if (page == HomePage.Startup && _administrator == true && !_restricted)
        {
            OpenStartupInventory(this, EventArgs.Empty);
            return;
        }
        if (page == HomePage.Assistant && !_restricted)
        {
            OpenPreferencePage(_tabs[page], content => { AddAssistantSettings(content); AddRemoteSettings(content); });
            return;
        }
        if (page == HomePage.General) RefreshDefaults();
        if (page == HomePage.Manage) UpdateManagement();
        ShowHomeContent(page);
    }

    /// <summary>保持已有导航，切换前清除凭据及撤销缓冲。密码编辑页不能跨账户复用。</summary>
    private void ShowHomeContent(HomePage page, Button? entry = null, PaperScrollPage? child = null)
    {
        _shell.SuspendLayout();
        _homeBody.SuspendLayout();
        try
        {
            var old = _drawerChild;
            _drawerChild = null;
            _drawerEntry = null;
            old?.Dispose();
            if (page == HomePage.Create && _homePage != HomePage.Create)
                _homeBack = _homePage is HomePage.Preference or HomePage.Role or HomePage.Workspace ? HomePage.Desktop : _homePage;
            _homePage = page;
            _drawerEntry = entry;
            _drawerChild = child;
            foreach (var (key, control) in _homePages) control.Visible = child == null && key == page;
            UpdateHomeHeader();
            if (child != null)
            {
                child.BackColor = CardLight;
                if (child is InlineCredentialEditor or AccountEditor) child.MountEditor(_homeBody);
                else _homeBody.Controls.Add(child);
            }
        }
        finally
        {
            _homeBody.ResumeLayout(true);
            _shell.ResumeLayout(true);
        }
        RefreshHome();
    }

    /// <summary>编辑器保留原本的校验和回调，账户设置中的分类直接占用右侧正文。</summary>
    private void MountHomeChild(Button entry, PaperScrollPage page, Action? populate)
    {
        HomePage destination = page switch
        {
            InlineCredentialEditor => HomePage.Credentials,
            AccountEditor => _editorFromCredentials ? HomePage.Role : HomePage.Create,
            _ when entry == _startupInventoryRow => HomePage.Startup,
            _ when entry == _workspaceRow => HomePage.Workspace,
            _ when entry == _tabs[HomePage.Assistant] => HomePage.Assistant,
            _ => HomePage.Preference
        };
        ShowHomeContent(destination, entry, page);
        populate?.Invoke();
    }

    /// <summary>按当前页面给出返回目标；不把首页导航混进连接后的抽屉历史。</summary>
    private void BackHome()
    {
        var page = _homePage switch
        {
            HomePage.Role when _accounts.Separate => HomePage.Manage,
            HomePage.Preference => HomePage.General,
            HomePage.Create when _homeBack == HomePage.Workspace => HomePage.Desktop,
            HomePage.Create when _homeBack != HomePage.Manage || _accounts.Separate => _homeBack,
            HomePage.Credentials when _credentialsFromHome => HomePage.Desktop,
            HomePage.Credentials or HomePage.Assistant or HomePage.Startup => HomePage.Display,
            _ => HomePage.Desktop
        };
        GoHome(page);
    }

    /// <summary>页头、左侧高亮和二级分类同时跟随页面变化。</summary>
    private void UpdateHomeHeader()
    {
        bool account = IsAccountPage;
        var current = _accounts.Selected;
        _homeTitle.Text = _homePage switch
        {
            HomePage.Checks => UiText.HomeChecks, HomePage.Log => UiText.ActivityLog,
            HomePage.General => UiText.HomeGeneral, HomePage.Create => UiText.HomeAdd,
            HomePage.Role => UiText.ChangeRole, HomePage.Workspace => UiText.Workspace,
            HomePage.Preference => _drawerEntry?.Text ?? UiText.HomeGeneral,
            _ => _accounts.Problem == null ? current.Name : UiText.CannotConfirm
        };
        _homeSubtitle.Text = _homePage switch
        {
            HomePage.Log => UiText.HomeLog, HomePage.General => UiText.HomeGeneralHint,
            _ when account && _accounts.Problem != null => _accounts.Problem,
            _ when account && !_accounts.Separate => UiText.DesktopAccount + " · " + UiText.DesktopData,
            _ when account => UiText.OwnAccount + " · " + (_accounts.Administrator == true ? UiText.Administrator : UiText.StandardRole) + " · " + UiText.SeparateData,
            _ => ""
        };
        _availability.Visible = _desktopTab.Visible = _optionsTab.Visible = account;
        _previous.Visible = _homePage is HomePage.Create or HomePage.Role or HomePage.Preference;
        bool desk = _homePage == HomePage.Desktop;
        _desktopTab.Mark(desk);
        _optionsTab.Mark(!desk);
        _desktopTab.Font = desk ? _sectionFont : _bodyFont;
        _optionsTab.Font = desk ? _bodyFont : _sectionFont;
        _optionsTab.Enabled = _accounts.Problem == null && _displayAccount != null;
        foreach (var (id, tab) in _tabs)
        {
            tab.Visible = account && !desk && (id != HomePage.Manage || _accounts.Separate);
            tab.Mark(id == _homePage);
        }
        _createLink.Mark(_homePage == HomePage.Create);
        _logLink.Mark(_homePage == HomePage.Log);
        _workLink.Mark(_homePage == HomePage.Workspace);
        ArrangeHome();
    }

    /// <summary>刷新会话和环境状态；轮询只更新变化的文字，不重新装载当前页。</summary>
    private void RefreshHome()
    {
        if (!_accountHome || _tile == null || _shell.IsDisposed) return;
        bool retained = _displaySession.HasValue;
        bool blocked = _accounts.Problem != null || _displayAccount == null || _lastPollError != null;
        _optionsTab.Enabled = !blocked;
        bool unavailable = blocked || !_rdpPrepared || _checkCapabilityIcon?.Text != "✓";
        bool busy = !_homeLive && (_keepPreviewRunning || _canDisconnect);
        var status = unavailable ? UiText.HomeBlocked : busy ? _connectionText!.Text : _homeLive ? UiText.Connected : retained ? UiText.Disconnected : UiText.HomeAvailable;
        Color tone = unavailable ? StatusErr : retained && !_homeLive ? StatusWarn : PaperFieldSurface.EditableInk;
        _checksLink.Mark(_homePage == HomePage.Checks, unavailable ? UiText.HomeBlocked : _checksFailed ? UiText.HomeReview : UiText.HomePassed,
            unavailable ? StatusErr : _checksFailed ? StatusWarn : PaperFieldSurface.EditableInk);
        _generalLink.Mark(_homePage is HomePage.General or HomePage.Preference, _updateOffer == null ? "" : "↑", PaperFieldSurface.Brass);
        foreach (var link in _accountLinks)
        {
            bool selected = link.Tag is LoginAccount account && account == _accounts.Selected;
            link.Mark(selected && (IsAccountPage || _homePage == HomePage.Role), selected && retained && !blocked ? "●" : "", tone);
        }
        _availability.ForeColor = tone;
        string badge = "●  " + status;
        bool layout = _availability.Text != badge;
        _availability.Text = badge;
        _endConnection.Visible = _homeLive;
        _endConnection.Enabled = _canDisconnect;
        _homeSignOut.Visible = retained;
        _homeSignOut.Enabled = _canLogoff && !blocked;
        _tile.Present(!_accounts.Separate ? 29 : _accounts.Administrator == true ? 30 : 28,
            _homeLive ? UiText.HomeEnter : retained ? UiText.Reconnect : UiText.ConnectChild,
            !blocked && _displaySession is { } id ? string.Format(UiText.HomeSession, id.Value) : UiText.HomeWindows, _homeLive);
        _tile.Enabled = !busy && !blocked;
        _tile.Watch.Enabled = _desktopReady;
        _accountNotice.ForeColor = blocked || _homeFailure != null ? StatusErr : TextMuted;
        _accountNotice.Text = blocked ? _accounts.Problem ?? UiText.OwnerMismatch : _homeFailure ??
            (unavailable ? UiText.HomeCheckHint : busy ? status : _homeLive ? "" : retained ? UiText.HomeRetained : _homeSaved ? UiText.HomeSaved : UiText.HomePassword);
        _accountNotice.Visible = _accountNotice.Text.Length > 0;
        _restoreRow.Enabled = !retained && !busy && !_homeLive && !blocked;
        _sizeHint.Visible = retained || busy;
        _inputHint.Visible = _restricted;
        if (layout) ArrangeHome();
    }

    /// <summary>环境未就绪时直达检查表；可连接时仍由原有入口复核账户和凭据。</summary>
    private void EnterFromTile(object? sender, EventArgs e)
    {
        if (_homeLive) { ResumeDesktop(false); return; }
        if (!_rdpPrepared || _checkCapabilityIcon?.Text != "✓") { GoHome(HomePage.Checks); return; }
        ConnectPreview(sender, e);
    }
}
