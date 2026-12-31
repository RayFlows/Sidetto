// 文件职责：管理账户首页的导航和布局。本机账户与远程桌面各自持有独立的连接和预览窗口。

namespace Sidetto.App;

using System.Drawing.Drawing2D;
using Sidetto.Core.Sessions;

internal sealed partial class ParchmentPreviewForm
{
    private enum HomePage { Desktop, Display, Credentials, Startup, Assistant, Checks, Create, Role, Workspace, Log, General, RemoteRdp }
    private readonly bool _accountHome;
    private HomePage _homePage;
    private Action? _returnFromCreate;
    private bool _homeSaved, _homeLive, _homeLayoutBusy;
    private ConnectionProblem? _homeFailure;
    private LinkLabel _viewErrors = null!, _failureHelp = null!;
    private PaperSurface _shell = null!;
    private Panel _rail = null!, _homeBody = null!, _desk = null!;
    private HomeContentSurface _contentSurface = null!;
    private HomePageHeading _heading = null!;
    private HomeLink _railHeading = null!, _toolsHeading = null!;
    private Button _endConnection = null!;
    private HomeLink _checksLink = null!, _createLink = null!, _workLink = null!, _logLink = null!, _generalLink = null!;
    private HomeLink _desktopTab = null!, _optionsTab = null!, _remoteRdpLink = null!;
    private RemoteRdpPage? _remoteRdp;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<IRemoteRdpWindow>? RemoteRdpWindowFactory { private get; set; }
    private readonly List<HomeLink> _accountLinks = [];
    private readonly Dictionary<HomePage, HomeLink> _tabs = [];
    private readonly Dictionary<HomePage, Control> _homePages = [];
    private SessionTile _tile = null!;
    private string? _wallpaperSid;
    private SessionId? _wallpaperSession;
    private int _wallpaperGeneration;
    private bool IsAccountPage => _homePage == HomePage.Desktop || _tabs.ContainsKey(_homePage);

    /// <summary>以客户端自身的纸面、字体和按钮组装桌面页。侧栏与内容区各自布局。</summary>
    private Panel BuildAccountShell()
    {
        var paper = new PaperSurface { Dock = DockStyle.Fill, Name = "AccountHome" };
        _shell = paper;
        paper.SuspendLayout();
        _contentSurface = new HomeContentSurface(this);
        _rail = new Panel { BackColor = HomeLink.RailPaper, Name = "HomeRail" };
        _checksLink = Link(UiText.HomeChecks, HomeIcon.Warning, (_, _) => GoHome(HomePage.Checks));
        _railHeading = Group(UiText.LoginAccounts);
        for (int i = 0; i <= LocalProfile.Limit; i++)
            _accountLinks.Add(Link("", HomeIcon.Desktop, ChooseHomeAccount));
        _createLink = Link(UiText.HomeAdd, HomeIcon.Add, (_, _) =>
        {
            if (_homePage == HomePage.Create) return;
            if (_accounts.CanCreate) EditAccount(true);
            else PaperDialog.Tell(this, UiText.HomeAdd, _accounts.Problem ?? (_accounts.HasSession ? UiText.SessionBlocked : UiText.HomeFull));
        });
        _toolsHeading = GroupLabel(UiText.HomeTools);
        _remoteRdpLink = Link(UiText.RemoteRdpName, HomeIcon.Remote, (_, _) => GoHome(HomePage.RemoteRdp));
        _workLink = Link(UiText.Workspace, HomeIcon.Folder, OpenWorkspacePage);
        _logLink = Link(UiText.ActivityLog, HomeIcon.Log, (_, _) => OpenHomeLog());
        _generalLink = Link(UiText.HomeGeneral, HomeIcon.Settings, (_, _) => GoHome(HomePage.General));
        _rail.Paint += (_, e) =>
        {
            int D(int n) => _rail.LogicalToDeviceUnits(n);
            if (HomeArtwork != null)
                e.Graphics.FillRectangle(HomeArtwork.Rail(RailBounds(Point.Empty)), e.ClipRectangle);
            using var rule = new Pen(HomeArtwork == null ? Color.FromArgb(201, 179, 143) : Color.FromArgb(115, 152, 104, 49));
            foreach (int y in new[] { _railHeading.Top - D(10), _toolsHeading.Top - D(10), _generalLink.Top - D(10) })
                e.Graphics.DrawLine(rule, D(29), y, _rail.Width - D(21), y);
        };
        _heading = new HomePageHeading(_titleFont, _bodyFont, _drawerArrowFont, TextOnLight, TextMuted, NavigateBack);
        _desktopTab = new(UiText.HomeDesktop, _sectionFont, _drawerArrowFont, _labelFont, HomeIcon.None, (_, _) => GoHome(HomePage.Desktop), HomeLink.Style.Tab);
        _optionsTab = new(UiText.HomeSettings, _bodyFont, _drawerArrowFont, _labelFont, HomeIcon.None, (_, _) => GoHome(HomePage.Display), HomeLink.Style.Tab);
        _homeBody = new SettingsPageHost(SettingsDensity.Comfortable) { BackColor = Color.Transparent, Name = "PageContent" };
        paper.Controls.AddRange([_rail, _contentSurface]);
        _contentSurface.Controls.AddRange([_heading, _desktopTab, _optionsTab, _homeBody]);
        foreach (var (page, title) in new[] { (HomePage.Display, UiText.HomeConnection), (HomePage.Credentials, UiText.HomeLogin),
            (HomePage.Startup, UiText.HomeStartup), (HomePage.Assistant, UiText.HomeAssistant) })
        {
            var tab = new HomeLink(title, _bodyFont, _drawerArrowFont, _labelFont, HomeIcon.None, (_, _) => GoHome(page, clickedTab: true), HomeLink.Style.Section);
            _tabs.Add(page, tab);
            _contentSurface.Controls.Add(tab);
        }
        _desk = new Panel { BackColor = Color.Transparent };
        _tile = new SessionTile(_bodyFont, _labelFont, EnterFromTile, EnterFromTile);
        _connectButton = _tile;
        _endConnection = MakePaperCommand(UiText.Disconnect, DisconnectPreview);
        _homeSignOut = MakePaperCommand(UiText.SignOutChild, LogoffChildSession);
        _homeSignOut.ForeColor = StatusErr;
        ((PaperCommandButton)_homeSignOut).FaceColor = Color.FromArgb(241, 223, 211);
        ((PaperCommandButton)_endConnection).FaceColor = PaperFieldSurface.Hover;
        _accountNotice = new SettingsCaption { Font = _labelFont, ForeColor = TextMuted };
        _viewErrors = new LinkLabel
        {
            Text = UiText.ViewErrors, Font = _labelFont, LinkColor = StatusErr, ActiveLinkColor = PaperFieldSurface.Brass,
            TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent, Visible = false
        };
        _viewErrors.LinkClicked += (_, _) => OpenHomeLog(errors: true);
        _failureHelp = FaqLink();
        _failureHelp.Visible = false;
        _desk.Controls.AddRange([_tile, _endConnection, _homeSignOut, _accountNotice, _viewErrors, _failureHelp]);
        RegisterHomePage(HomePage.Desktop, _desk);
        BuildCheckRows(paper);
        var checks = new PaperScrollPage();
        checks.SetPageContent(_checkRows);
        foreach (Control cell in _checkRows.Controls)
        {
            if (_checkRows.GetColumn(cell) == 1)
                DrawerMetrics.Bind(cell, () => cell.MinimumSize = new Size(0, cell.LogicalToDeviceUnits(50)));
            DrawerMetrics.Margin(cell, 5, 0, 5, 0);
        }
        RegisterHomePage(HomePage.Checks, checks);
        BuildHomeOptions();
        BuildHomeLog();
        ApplyHomeParchment(_previewPreferences.Theme == HomeTheme.Parchment);
        paper.SizeChanged += (_, _) => ArrangeHome();
        paper.DpiChangedAfterParent += (_, _) => ArrangeHome();
        paper.VisibleChanged += (_, _) => ArrangeHome();
        paper.ResumeLayout(false);
        GoHome(HomePage.Desktop);
        return paper;

        HomeLink Group(string text)
        {
            var heading = new HomeLink(text, _sectionFont, _drawerArrowFont, _labelFont, HomeIcon.None,
                (sender, _) =>
                {
                    ((HomeLink)sender!).ToggleGroup();
                    ArrangeHome();
                }, HomeLink.Style.Group);
            _rail.Controls.Add(heading);
            return heading;
        }

        HomeLink GroupLabel(string text)
        {
            var heading = new HomeLink(text, _sectionFont, _drawerArrowFont, _labelFont, HomeIcon.None,
                (_, _) => { }, HomeLink.Style.GroupLabel);
            _rail.Controls.Add(heading);
            return heading;
        }

        HomeLink Link(string text, HomeIcon symbol, EventHandler click)
        {
            var link = new HomeLink(text, _bodyFont, _drawerArrowFont, _labelFont, symbol, click);
            _rail.Controls.Add(link);
            return link;
        }
    }

    /// <summary>常用页面长期保留。含密码、启动项和实时状态的子页在离开时单独释放。</summary>
    private void RegisterHomePage(HomePage id, Control view)
    {
        view.Dock = DockStyle.Fill;
        view.Visible = false;
        _homePages.Add(id, view);
        _homeBody.Controls.Add(view);
    }

    /// <summary>按 236 像素侧栏、760 像素正文和 16:9 入口布局；英文分类允许换行。</summary>
    private void ArrangeHome()
    {
        if (_homeLayoutBusy || _shell == null || _shell.IsDisposed || _shell.Width < 1 || _tile == null) return;
        _homeLayoutBusy = true;
        try
        {
            int D(int n) => _shell.LogicalToDeviceUnits(n);
            int TextWidth(Control b) => TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int rail = D(236), h = _shell.Height, y = D(14);
            _rail.SetBounds(0, 0, rail, h);
            // 侧栏和正文都由父级裁到铜框内沿。正文左下角在内沿上收口。
            int rim = D(BronzeWindowFrame.RimWidth);
            _contentSurface.SetBounds(rail, 0, Math.Max(1, _shell.Width - rail), Math.Max(1, h - rim));
            // 账户全部展开时也要为远程桌面和底部设置留出位置。
            int rows = 5 + (_railHeading.Expanded ? 1 + _accountLinks.Count(link => link.Tag != null) : 0);
            int step = Math.Min(h < D(520) ? D(39) : D(46), Math.Max(D(30), (h - D(145)) / rows));
            void Place(HomeLink item, bool show = true, bool heading = false)
            {
                if (show) item.SetBounds(D(13), y, rail - D(22), heading ? D(32) : step - D(4));
                item.Visible = show;
                if (show) y += heading ? D(36) : step;
            }
            Place(_checksLink);
            y += D(18);
            Place(_railHeading, heading: true);
            foreach (var link in _accountLinks) Place(link, _railHeading.Expanded && link.Tag != null);
            Place(_createLink, _railHeading.Expanded);
            y += D(18);
            Place(_toolsHeading, heading: true);
            Place(_remoteRdpLink);
            Place(_workLink);
            Place(_logLink);
            y = Math.Max(y + D(15), h - step - D(8));
            Place(_generalLink);
            _rail.Invalidate();
            int contentWidth = _contentSurface.Width - rim;
            int width = Math.Clamp(contentWidth - D(64), 1, D(760));
            int x = (contentWidth - width) / 2;
            _heading.Arrange(x, width, IsAccountPage, _homePage is HomePage.Role or HomePage.Create);
            y = _heading.Bottom + D(IsAccountPage ? 10 : 16);
            if (IsAccountPage)
            {
                _desktopTab.SetBounds(x, y, TextWidth(_desktopTab) + D(8), D(34));
                _optionsTab.SetBounds(_desktopTab.Right + D(22), y, TextWidth(_optionsTab) + D(8), D(34));
                y += D(50);
                if (_homePage != HomePage.Desktop)
                {
                    int left = x;
                    foreach (var tab in _tabs.Values)
                    {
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
            y = retained ? D(54) : 0;
            _endConnection.SetBounds(0, 0, TextWidth(_endConnection) + D(34), D(42));
            _homeSignOut.SetBounds(_homeLive ? _endConnection.Right + D(10) : 0, 0, TextWidth(_homeSignOut) + D(34), D(42));
            int help = _failureHelp.Visible ? TextWidth(_failureHelp) + D(10) : 0;
            int action = _viewErrors.Visible ? TextWidth(_viewErrors) + D(18) + help : 0;
            int noteWidth = Math.Max(1, width - (action > 0 ? action + D(12) : 0));
            int noteHeight = _homeLive && action == 0 ? 0 : Math.Max(D(35),
                TextRenderer.MeasureText(_accountNotice.Text, _accountNotice.Font, new Size(noteWidth, int.MaxValue),
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.WordBreak).Height + D(2));
            int limit = _homeBody.Height - y - D(10) - noteHeight;
            _tile.SetBounds(0, y, width, Math.Max(1, Math.Min(width * 9 / 16, limit)));
            _accountNotice.SetBounds(0, _tile.Bottom + D(10), noteWidth, noteHeight);
            _viewErrors.SetBounds(width - action, _accountNotice.Top, Math.Max(0, action - help - D(8)), noteHeight);
            _failureHelp.SetBounds(width - help, _accountNotice.Top, help, noteHeight);
        }
        finally { _homeLayoutBusy = false; }
    }

    /// <summary>首页切换装扮只替换画刷和文字样式。保留各页的滚动位置、壁纸和预览窗口。</summary>
    private void ApplyHomeParchment(bool enabled)
    {
        if (enabled == (HomeArtwork != null)) return;
        var previous = HomeArtwork;
        HomeArtwork = enabled ? new ParchmentArtwork() : null;
        ApplyLinks(_shell);
        _heading.Title.ForeColor = enabled ? Color.FromArgb(57, 51, 67) : TextOnLight;
        _heading.RuleColor = enabled ? ParchmentArtwork.Rule : HomePageHeading.DefaultRule;
        foreach (var (id, page) in _homePages)
        {
            if (page is not PaperScrollPage) continue;
            page.BackColor = enabled ? Color.Transparent : id == HomePage.Checks ? Color.Empty : CardLight;
        }
        _tile.SetParchment(enabled);
        previous?.Dispose();
        _shell.Invalidate(true);
        Invalidate();

        // 日志筛选按钮也使用和账户设置相同的二级页签，只在切换装扮时遍历。
        void ApplyLinks(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is HomeLink link) link.SetArtwork(HomeArtwork, _sectionFont);
                else if (child.HasChildren) ApplyLinks(child);
            }
        }
    }

    /// <summary>衬纸从左侧铜框内沿开始，覆盖正文左侧圆弧。原点是首页容器在当前绘图区域中的位置。</summary>
    private Rectangle RailBounds(Point origin)
    {
        int rim = _shell.LogicalToDeviceUnits(BronzeWindowFrame.RimWidth);
        return new Rectangle(origin.X + rim, origin.Y,
            _rail.Width - rim + _shell.LogicalToDeviceUnits(AccountHomeCornerRadiusDip), _contentSurface.Height);
    }

    /// <summary>同一张正文纸由正文容器和窗框内沿共用，右边的铜框不占用纸张宽度。</summary>
    private void PaintHomePage(Graphics graphics, GraphicsPath outline, Point origin)
    {
        if (HomeArtwork == null) _shell.PaintPath(graphics, outline, origin);
        else
        {
            int width = _contentSurface.Width - _shell.LogicalToDeviceUnits(BronzeWindowFrame.RimWidth);
            var bounds = new Rectangle(origin.X, origin.Y, width, _contentSurface.Height);
            graphics.FillPath(HomeArtwork.Page(bounds), outline);
        }
    }

    /// <summary>将侧栏底色和正文纸纹延续到整块首页与铜框共用的内沿，纹理原点与正文一致。</summary>
    public void PaintHomePaper(Graphics graphics, GraphicsPath inner)
    {
        int split = _shell.Left + _contentSurface.Left;
        var state = graphics.Save();
        graphics.SetClip(new Rectangle(0, 0, split, ClientSize.Height), CombineMode.Intersect);
        using var rail = new SolidBrush(_rail.BackColor);
        graphics.FillPath(HomeArtwork?.Rail(RailBounds(_shell.Location)) ?? rail, inner);
        graphics.Restore(state);
        var right = graphics.Save();
        graphics.SetClip(Rectangle.FromLTRB(split, 0, ClientSize.Width, ClientSize.Height), CombineMode.Intersect);
        PaintHomePage(graphics, inner, new Point(split, _shell.Top + _contentSurface.Top));
        graphics.Restore(right);
    }

    /// <summary>右侧主页容器的纸面。左侧圆角直接绘制，避免 Region 裁切产生锯齿和底角残影。</summary>
    private sealed class HomeContentSurface : Panel
    {
        private readonly ParchmentPreviewForm _home;

        /// <summary>正文和窗口内沿共用外层纸面持有的纹理，透明子控件从此容器取得背景。</summary>
        internal HomeContentSurface(ParchmentPreviewForm home)
        {
            _home = home;
            Name = "HomeContentSurface";
            Margin = Padding.Empty;
            BackColor = home._shell.BackColor;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        /// <summary>用同一个闭合轮廓画出正文两处左侧圆角，右边沿由外层铜框裁切。</summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width < 3 || Height < 3) return;
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.GammaCorrected;
            using var rail = new SolidBrush(HomeLink.RailPaper);
            graphics.FillRectangle(_home.HomeArtwork?.Rail(_home.RailBounds(new Point(-Left, -Top))) ?? rail, e.ClipRectangle);

            // 顶部与标题栏相接，其余三边对齐像素中心。
            var paperBounds = new RectangleF(.5f, 0, Width - 1f, Height - .5f);
            float radius = Math.Min(LogicalToDeviceUnits(AccountHomeCornerRadiusDip), Math.Min(paperBounds.Width, paperBounds.Height) / 2f);
            float diameter = radius * 2f;
            using GraphicsPath outline = new();
            outline.AddLine(paperBounds.Left + radius, paperBounds.Top, paperBounds.Right, paperBounds.Top);
            outline.AddLine(paperBounds.Right, paperBounds.Top, paperBounds.Right, paperBounds.Bottom);
            outline.AddLine(paperBounds.Right, paperBounds.Bottom, paperBounds.Left + radius, paperBounds.Bottom);
            outline.AddArc(paperBounds.Left, paperBounds.Bottom - diameter, diameter, diameter, 90, 90);
            outline.AddLine(paperBounds.Left, paperBounds.Bottom - radius, paperBounds.Left, paperBounds.Top + radius);
            outline.AddArc(paperBounds.Left, paperBounds.Top, diameter, diameter, 180, 90);
            outline.CloseFigure();
            _home.PaintHomePage(graphics, outline, Point.Empty);
        }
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
            return;
        }
        GoHome(HomePage.Desktop);
    }

    /// <summary>重新绑定前释放上个账户的编辑器，避免把旧页面的操作应用给另一个身份。</summary>
    private void PresentHomeAccount()
    {
        for (int i = 0; i < _accountLinks.Count; i++)
        {
            var link = _accountLinks[i];
            var profile = i == 0 ? null : _accounts.Profiles.ElementAtOrDefault(i - 1);
            var account = i == 0 ? _accounts.Desktop : profile?.Account;
            link.Visible = _railHeading.Expanded && account != null;
            link.Tag = account;
            link.Text = i == 0 ? UiText.DesktopAccount : account?.Name ?? "";
            link.Enabled = i == 0 || profile?.Administrator != null;
            link.Mark(false, icon: i == 0 ? HomeIcon.Desktop : profile?.Administrator == true ? HomeIcon.Admin : HomeIcon.User);
        }
        if (_homePage is HomePage.Assistant or HomePage.Role or HomePage.Credentials or HomePage.Create or HomePage.Startup)
            GoHome(HomePage.Desktop);
        else UpdateHomeHeader();
    }

    /// <summary>固定入口直接切页；编辑器和偏好详情通过同一个宿主装载，避免重新创建 RDP。</summary>
    private void GoHome(HomePage page, bool clickedTab = false)
    {
        if (_shell == null || _shell.IsDisposed) return;
        if (page == HomePage.Display)
        {
            SetDrawerOpen(false, animate: false);
        }
        if (page == _homePage && _drawerChild != null) return;
        if (page == HomePage.Credentials) { ManageCredentials(_credentialsRow, EventArgs.Empty); return; }
        if (page == HomePage.Startup && _access.DesktopStartup(_administrator == true))
        {
            OpenStartupInventory(this, EventArgs.Empty);
            return;
        }
        if (page == HomePage.Startup && _access.Independent && _administrator == true && _independentAgentInstalled)
        {
            OpenIndependentStartup(clickedTab);
            return;
        }
        if (page == HomePage.Startup)
            _startupHint.Text = !_access.Verified ? UiText.OwnerMismatch :
                _administrator != true ? AdministratorPrivilegeHint : UiText.IndependentStartupInstall;
        if (page == HomePage.Assistant && AssistantAvailable)
        {
            OpenPreferencePage(_tabs[page], content =>
            {
                AddAssistantSettings(content);
                if (_access.DesktopAgent) AddRemoteSettings(content);
            });
            return;
        }
        if (page == HomePage.RemoteRdp && _remoteRdp == null)
        {
            _remoteRdp = new RemoteRdpPage(_bodyFont, _labelFont, RemoteRdpWindowFactory)
            {
                BackColor = HomeArtwork == null ? CardLight : Color.Transparent
            };
            _remoteRdp.Connection.Changed += UpdateRemoteRdpLink;
            RegisterHomePage(page, _remoteRdp);
        }
        if (page == HomePage.General) RefreshDefaults();
        ShowHomeContent(page);
    }

    /// <summary>保持已有导航，切换前清除凭据及撤销缓冲。密码编辑页不能跨账户复用。</summary>
    private void ShowHomeContent(HomePage page, Button? entry = null, PaperScrollPage? child = null, Action? reopen = null)
    {
        _shell.SuspendLayout();
        _homeBody.SuspendLayout();
        try
        {
            if (_homePage == HomePage.General && page != HomePage.General) EndHotkeyRecording();
            var old = _drawerChild;
            _drawerChild = null;
            _drawerEntry = null;
            old?.Dispose();
            // 添加页可从任一入口打开。只记重建来源页的方法，不保留已销毁的编辑器及草稿。
            if (page != HomePage.Create) _returnFromCreate = reopen ?? (() => GoHome(page));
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
            _ => throw new InvalidOperationException(nameof(MountHomeChild))
        };
        Action? reopen = destination switch
        {
            HomePage.Workspace => () => OpenWorkspacePage(_workLink, EventArgs.Empty),
            HomePage.Role => () => EditAccount(false, true),
            HomePage.Credentials when _credentialsFromHome => () => ManageCredentials(_tile, EventArgs.Empty),
            _ => null
        };
        ShowHomeContent(destination, entry, page, reopen);
        populate?.Invoke();
    }

    /// <summary>按当前页面给出返回目标；不把首页导航混进连接后的抽屉历史。</summary>
    private void BackHome()
    {
        if (_homePage == HomePage.Create && _returnFromCreate != null)
        {
            // 身份、角色或会话归属有变化时，轮询会关闭编辑器，旧入口不再适用。
            RefreshSessionNow();
            if (_homePage == HomePage.Create) _returnFromCreate();
            return;
        }
        var page = _homePage switch
        {
            HomePage.Role when _accounts.Separate => HomePage.Credentials,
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
        _heading.Title.Text = _homePage switch
        {
            HomePage.RemoteRdp => UiText.RemoteRdpTitle,
            HomePage.Checks => UiText.HomeChecks, HomePage.Log => UiText.ActivityLog,
            HomePage.General => UiText.HomeGeneral, HomePage.Create => UiText.HomeAdd,
            HomePage.Role => UiText.ChangeRole, HomePage.Workspace => UiText.Workspace,
            _ => _accounts.Problem == null ? current.Name : UiText.CannotConfirm
        };
        _heading.Subtitle.Text = _homePage switch
        {
            HomePage.RemoteRdp => UiText.RemoteRdpSubtitle,
            HomePage.Log => UiText.HomeLog, HomePage.General => UiText.HomeGeneralHint,
            _ when account && _accounts.Problem != null => _accounts.Problem,
            _ when account && !_accounts.Separate => UiText.DesktopAccount + " · " + UiText.DesktopData,
            _ when account => UiText.OwnAccount + " · " + (_accounts.Administrator == true ? UiText.Administrator : UiText.StandardRole) + " · " + UiText.SeparateData,
            _ => ""
        };
        _desktopTab.Visible = _optionsTab.Visible = account;
        bool desk = _homePage == HomePage.Desktop;
        _desktopTab.Mark(desk);
        _optionsTab.Mark(!desk);
        _desktopTab.Font = desk ? _sectionFont : _bodyFont;
        _optionsTab.Font = desk ? _bodyFont : _sectionFont;
        _optionsTab.Enabled = _accounts.Problem == null && _displayAccount != null;
        foreach (var (id, tab) in _tabs)
        {
            tab.Visible = account && !desk;
            tab.Mark(id == _homePage);
        }
        _createLink.Mark(_homePage == HomePage.Create);
        UpdateLogBadge();
        _workLink.Mark(_homePage == HomePage.Workspace);
        UpdateRemoteRdpLink();
        ArrangeHome();
    }

    /// <summary>切到其他页后仍可看到远程连接状态。这里不读取本机的账户、环境或会话编号。</summary>
    private void UpdateRemoteRdpLink()
    {
        var session = _remoteRdp?.Connection;
        bool selected = _homePage == HomePage.RemoteRdp;
        bool error = session?.Status.Error == true;
        string badge = selected ? "" : error ? "!" : session?.Profile != null ? "●" : "";
        _remoteRdpLink.Mark(selected, badge, error ? StatusErr : PaperFieldSurface.EditableInk);
    }

    /// <summary>刷新会话和环境状态；轮询只更新变化的文字，不重新装载当前页。</summary>
    private void RefreshHome()
    {
        if (!_accountHome || _tile == null || _shell.IsDisposed) return;
        bool retained = _displaySession.HasValue;
        bool blocked = _accounts.Problem != null || _displayAccount == null || _lastPollError != null;
        _optionsTab.Enabled = !blocked;
        bool unavailable = blocked || !ConnectionEnvironmentReady;
        bool busy = !_homeLive && (_keepPreviewRunning || _canDisconnect);
        bool failed = _homeFailure != null && !_homeLive;
        var status = unavailable ? UiText.HomeBlocked : failed ? UiText.HomeFailed : busy ? _connectionStatus : _homeLive ? UiText.Connected : retained ? UiText.Disconnected : UiText.HomeAvailable;
        Color tone = unavailable || failed ? StatusErr : retained && !_homeLive ? StatusWarn :
            _homeLive ? Color.FromArgb(54, 101, 70) : PaperFieldSurface.EditableInk;
        bool error = unavailable || _checkError;
        bool review = _checksFailed || (_accounts.Separate ? _separateSupport : _desktopSupport)?.NeedsReview == true;
        _checksLink.Mark(_homePage == HomePage.Checks, error ? UiText.HomeBlocked : review ? UiText.HomeReview : UiText.HomePassed,
            icon: error ? HomeIcon.Error : review ? HomeIcon.Warning : HomeIcon.Pass);
        _generalLink.Mark(_homePage == HomePage.General, _updateOffer == null ? "" : "↑", PaperFieldSurface.Brass);
        foreach (var link in _accountLinks)
        {
            bool selected = link.Tag is LoginAccount account && account == _accounts.Selected;
            link.Mark(selected && (IsAccountPage || _homePage == HomePage.Role), selected && retained && !blocked ? "●" : "", tone);
        }
        _heading.Status.ForeColor = tone;
        string badge = "●  " + status;
        bool layout = _heading.Status.Text != badge;
        _heading.Status.Text = badge;
        _endConnection.Visible = _homeLive;
        _endConnection.Enabled = _canDisconnect;
        _homeSignOut.Visible = retained;
        _homeSignOut.Enabled = _canLogoff && !blocked;
        RefreshWallpaper(blocked);
        _tile.Present(
            _homeLive ? UiText.HomeEnter : retained ? UiText.Reconnect : UiText.ConnectChild,
            !blocked && _displaySession is { } id ? string.Format(UiText.HomeSession, id.Value) : UiText.HomeWindows,
            _homeLive, retained || _homeLive);
        _tile.Enabled = !busy && !blocked;
        _tile.Watch.Enabled = _tile.Enabled && (!_homeLive || _desktopReady);
        _accountNotice.ForeColor = blocked || failed ? StatusErr : TextMuted;
        string note = _lastPollError != null ? UiText.HomeStatusError : blocked ? _accounts.Problem ?? UiText.OwnerMismatch : _homeFailure?.Summary ??
            (unavailable ? UiText.HomeCheckHint : busy ? status : _homeLive ? "" : retained ? UiText.HomeRetained : _homeSaved ? UiText.HomeSaved : UiText.HomePassword);
        layout |= _accountNotice.Text != note;
        _accountNotice.Text = note;
        _accountNotice.Visible = note.Length > 0;
        _failureHelp.Visible = _viewErrors.Visible = _lastPollError != null || !blocked && failed;
        _restoreRow.Enabled = !retained && !busy && !_homeLive && !blocked;
        foreach (var (sizeHint, inputHint) in _viewHints)
        {
            sizeHint.Visible = retained;
            inputHint.Text = _access.Independent ? (_independentAgentInstalled ? UiText.IndependentMouseLive :
                UiText.IndependentMouse + " " + UiText.IndependentMouseInstall) :
                _access.DesktopAgent ? UiText.HomeClipboardHint : UiText.OwnerMismatch;
            inputHint.Visible = !_access.DesktopAgent || _homeLive;
        }
        if (layout) ArrangeHome();
    }

    /// <summary>壁纸属于账户。断开或注销后保留，重新连接时才刷新；归属不明时隐藏。</summary>
    private void RefreshWallpaper(bool blocked)
    {
        string? sid = blocked ? null : _displayAccount?.Sid;
        bool changed = sid != _wallpaperSid;
        if (changed)
        {
            _wallpaperSid = sid;
            _wallpaperSession = null;
            _wallpaperGeneration++;
            bool cached = _tile.ShowWallpaper(sid);
            if (!cached && sid != null && !_homeLive && SessionWallpaper.CanRestore(_settingsKey, sid))
                _ = LoadWallpaperAsync(sid, _wallpaperGeneration);
        }
        if (!_homeLive) { _wallpaperSession = null; return; }
        if (sid == null || _displaySession is not { } session || session == _wallpaperSession ||
            _previewPanel.PreviewControl.VerifiedConnectionTarget != session || _displayAccount != _connectingAccount) return;
        _wallpaperSession = session;
        if (!SessionWallpaper.CanRestore(_settingsKey, sid)) SessionWallpaper.Remember(_settingsKey, sid, true);
        _ = LoadWallpaperAsync(sid, ++_wallpaperGeneration);
    }

    /// <summary>同一身份读不到新壁纸时保留原图。迟到的结果不可覆盖其他账户。</summary>
    private async Task LoadWallpaperAsync(string sid, int generation)
    {
        var image = await Task.Run(() => SessionWallpaper.ReadProfile(sid));
        if (image == null) return;
        if (IsDisposed || Disposing || _tile.IsDisposed || generation != _wallpaperGeneration || _wallpaperSid != sid)
        {
            image.Dispose();
            return;
        }
        _tile.StoreWallpaper(sid, image);
        _tile.ShowWallpaper(sid);
    }

    /// <summary>删除后作废正在读取的旧图和该 SID 的恢复标记。</summary>
    private void ForgetWallpaper(string sid)
    {
        if (_wallpaperSid == sid) { _wallpaperGeneration++; _wallpaperSid = null; }
        _tile.StoreWallpaper(sid, null);
        SessionWallpaper.Remember(_settingsKey, sid, false);
    }

    private bool _watchRequest;
    private bool _watchOnSubmit;

    /// <summary>只清除本次点击的临时选择。已提交的连接和凭据页分别持有自己的选择。</summary>
    private void ResetEntryMode() => _watchRequest = false;

    /// <summary>环境未就绪时直达检查表；观看与操作共用同一条账户和凭据核验路径。</summary>
    private void EnterFromTile(object? sender, EventArgs e)
    {
        bool watch = sender == _tile.Watch;
        if (_homeLive) { ResumeDesktop(watch); return; }
        if (!ConnectionEnvironmentReady) { GoHome(HomePage.Checks); return; }
        _watchRequest = watch;
        try { ConnectPreview(sender, e); }
        finally { ResetEntryMode(); }
    }
}
