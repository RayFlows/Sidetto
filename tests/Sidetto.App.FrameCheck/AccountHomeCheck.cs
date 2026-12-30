// 文件职责：给正式账户首页和原生预览窗口做双窗回归；模拟会话和身份，不向 Windows 发起登录。
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.FrameCheck;

/// <summary>与 FirstUseSessions 的 1、9 号会话配套，任何账户变更都必须使测试失败。</summary>
internal sealed class FrameAccounts : ILocalAccounts
{
    public LoginAccount Desktop { get; } = new("Stage", "desktop", "test");
    public IReadOnlyList<LoginAccount> Registered { get; init; } = [];
    public string? SelectedSid { get; set; }
    internal string? Owner = "desktop";
    /// <summary>仅在测试登记的账户中检查名称。</summary>
    public bool Exists(string name) => Registered.Any(user => user.Name == name);
    /// <summary>固定使用模拟管理员的 SID 判断类型。</summary>
    public bool IsAdministrator(LoginAccount account) => account.Sid == "admin";
    /// <summary>主桌面和子会话分别验证当前模拟身份。</summary>
    public bool Matches(LoginAccount account, SessionId session) =>
        session.Value == 1 && account == Desktop || session.Value == 9 && account.Sid == Owner;
    /// <summary>只核对模拟凭据中的用户名。</summary>
    public bool Matches(LoginAccount account, WindowsChildSessionCredentials credential) => account.Name == credential.UserName;
    /// <summary>窗口验收不应创建账户。</summary>
    public LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credential) => throw new NotSupportedException();
    /// <summary>窗口验收不应调整权限。</summary>
    public void SetAdministrator(LoginAccount account, bool enabled) => throw new NotSupportedException();
    /// <summary>窗口验收不应删除账户。</summary>
    public bool Delete(LoginAccount account, bool administrator) => throw new NotSupportedException();
}

internal static partial class AccountHomeCheck
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>使用正式入口和系统控件，只模拟登录完成事件及观看层的显示状态。</summary>
    internal static int Run(string image, bool interactive = false)
    {
        var accounts = new FrameAccounts { Registered = [new("Sidetto-Admin", "admin", "test"), new("Sidetto", "standard", "test")] };
        var sessions = new Program.FirstUseSessions();
        sessions.EnableAsync().GetAwaiter().GetResult();
        using var client = new HttpClient();
        string id = Guid.NewGuid().ToString("N"), key = $@"Software\Sidetto.FrameCheck\{id}";
        var vault = new AccountVault(_ => new(() => false, () => null, _ => throw new NotSupportedException(),
            () => throw new NotSupportedException()));
        using var backdrop = new Form
        {
            BackColor = Color.FromArgb(37, 131, 197),
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Bounds = Screen.PrimaryScreen!.Bounds,
            TopMost = true,
        };
        int drawerMeasures = 0;
        using var home = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(id), Path.GetDirectoryName(image),
            pollSessions: false, sessionInspector: sessions, settingsKey: key, updateFeed: new ReleaseUpdateFeed(client, "1.0.0", null),
            localAccounts: accounts, vault: vault, accountHome: true, registerDesktopKeys: false,
            enableChildSessions: sessions.EnableAsync, signOutSession: _ => throw new NotSupportedException(),
            requestPreviewConnection: _ => throw new NotSupportedException(), readRemoteApps: () => default,
            showAccountDialog: interactive ? null : dialog =>
                dialog is SessionWindowDialog ? DialogResult.OK : dialog.ShowDialog())
        {
            SettingsWorkArea = bounds => { drawerMeasures++; return Program.RightEdge(bounds); }, TopMost = true
        };
        home.Disposed += (_, _) => Registry.CurrentUser.DeleteSubKey(key, false);
        backdrop.Show();
        home.Show(backdrop);
        if (interactive)
        {
            Application.Run(home);
            return 0;
        }
        Program.Settle();
        T Get<T>(string field) => (T)typeof(ParchmentPreviewForm).GetField(field, Hidden)!.GetValue(home)!;
        void Call(string method, params object[] values) => typeof(ParchmentPreviewForm).GetMethod(method, Hidden)!.Invoke(home, values);
        void Click(string title) => All(home).OfType<Button>().Single(b => b.Visible && b.Text == title).PerformClick();
        void Save(Form frame, string? suffix = null)
        {
            frame.Activate();
            Program.Settle(120);
            using var pixels = new Bitmap(frame.ClientSize.Width, frame.ClientSize.Height);
            using (var graphics = Graphics.FromImage(pixels))
            {
                var dc = graphics.GetHdc();
                try { Check(PrintWindow(frame.Handle, dc, 1), "仅采集验收窗口"); }
                finally { graphics.ReleaseHdc(dc); }
            }
            CheckSectionHeadingRules(frame, pixels);
            CheckActivityHeadingRule(frame, pixels);
            pixels.Save(suffix == null ? image : Path.ChangeExtension(image, suffix + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            if (ReferenceEquals(frame, home)) CheckHomeHeadingRule(home, pixels);
        }
        // 按控件的实际滚动范围采集末屏，不移动系统指针，短页只保留一张图。
        void SaveEnd(Form frame, string suffix, Control lastRow)
        {
            var page = All(frame).OfType<PaperScrollPage>().Single(item => item.Visible && item.Contains(lastRow));
            var start = page.CapturePosition();
            page.RestorePosition(start with { Y = int.MaxValue });
            Check(page.IsRowVisible(lastRow), $"滚到末屏可以完整看到「{lastRow.Text}」");
            if (page.CapturePosition().Y != start.Y) Save(frame, suffix);
            page.RestorePosition(start);
        }
        // 通过四标签中的登录入口检查两类账户的操作边界，不填写或提交任何凭据。
        void CheckLoginPage(bool separate)
        {
            Click(UiText.HomeLogin);
            var editor = All(home).OfType<InlineCredentialEditor>().Single(item => item.Visible);
            var actions = All(editor).OfType<SettingsActionRow>().Where(item => item.Visible).ToArray();
            Check(actions.Any(row => row.Text == UiText.SaveCredentials) &&
                actions.Any(row => row.Text == UiText.ConnectOnce), "登录与账户页保留保存凭据和仅本次连接");
            Check(actions.Any(row => row.Text == UiText.ChangeRole) == separate &&
                actions.Any(row => row.Text == UiText.DeleteOwn) == separate, "更改类型和删除账户只在独立账户下显示");
            CheckRows(home);
            string name = separate ? "login-independent" : "login-desktop";
            Save(home, name);
            SaveEnd(home, name + "-end", actions.Single(row => row.Text == (separate ? UiText.DeleteOwn : UiText.ConnectOnce)));
            Click(UiText.HomeDesktop);
            Check(editor.IsDisposed, "离开登录与账户页释放原凭据编辑器");
        }
        var tile = Get<SessionTile>("_tile");
        var panel = Get<ChildSessionPreviewPanel>("_previewPanel");
        var preview = panel.PreviewControl;
        var host = Get<PreviewHostWindow>("_previewHost");
        Check(home.Visible && !host.Visible && home.Text == Sidetto.App.Program.DisplayName && tile.Visible &&
            tile.Text == UiText.ConnectChild, "主页只保留品牌标题");
        Check(tile.Watch is { Visible: true, Enabled: true } && tile.Watch.Text == UiText.WatchMode,
            "首次连接前可直接选观看模式");
        Save(home);
        CheckHomeSurfaceEdges(home, Get<Panel>("_centerCard"), image, backdrop.BackColor);
        Check(Get<bool>("_rdpPrepared") && preview.IsHandleCreated, "隐藏预览窗也能准备原生控件");
        nint handle = preview.Handle;
        CheckCorners(tile);
        Size initial = home.Size;
        home.Size += new Size(120, 85);
        Message maximize = Message.Create(home.Handle, 0x0112, 0xf030, 0);
        Check(home.HandleWindowFrameMessage(ref maximize) && !home.MaximizeBox && home.MinimumSize == initial &&
            home.MaximumSize == initial && home.Size == initial && host.MaximizeBox && host.MaximumSize.IsEmpty, "固定首页，保留预览缩放");
        Program.Settle(60);
        Check(tile.Height > 150 && tile.Width > 400 && Get<HomeLink>("_generalLink").Bottom <=
            Get<Panel>("_rail").Height, "工作区内保留桌面和通用设置");
        var accountsHeading = Get<HomeLink>("_railHeading");
        var toolsHeading = Get<HomeLink>("_toolsHeading");
        Check(accountsHeading.Font.Bold && accountsHeading.Font.Size >= Get<HomeLink>("_workLink").Font.Size &&
            toolsHeading.AccessibilityObject.Role == AccessibleRole.StaticText && !toolsHeading.TabStop,
            "分组标题字重清晰，工具标题是静态层级");
        Click(UiText.LoginAccounts);
        Call("RefreshSessionStatus");
        Check(tile.Visible && !Get<HomeLink>("_createLink").Visible && Get<HomeLink>("_workLink").Visible &&
            Get<HomeLink>("_logLink").Visible && !accountsHeading.Expanded,
            "收起账户不改变右页或工具组，轮询后仍收起");
        toolsHeading.PerformClick();
        Check(Get<HomeLink>("_logLink").Visible && Get<HomeLink>("_generalLink").Visible,
            "工具标题不折叠且工具项保持可见");
        Save(home, "collapsed");
        Click(UiText.LoginAccounts);
        Click(UiText.HomeChecks);
        home.DisplayPrivilegeCheck(false);
        Call("UpdateChecks");
        Call("RefreshHome");
        var checks = Get<HomeLink>("_checksLink");
        Check(checks.AccessibleDescription == UiText.HomeReview, "普通权限显示黄色提醒");
        Save(home, "review");
        home.DisplayPrivilegeCheck(true);
        Call("UpdateChecks");
        Call("RefreshHome");
        Check(checks.AccessibleDescription == UiText.HomePassed, "检查通过时选中项仍使用绿色");
        Save(home, "passed");
        Call("UpdateCapabilityCheck", false);
        Call("UpdateChecks");
        Call("RefreshHome");
        Check(checks.AccessibleDescription == UiText.HomeBlocked, "未启用时显示红叉");
        Save(home, "blocked");
        Call("RefreshSessionStatus");
        Click(UiText.HomeGeneral);
        Program.Settle(100);
        Check(All(home).OfType<SettingsSwitch>().Where(s => s.Visible).Any(s => s.Height >= s.LogicalToDeviceUnits(48)) &&
            All(home).OfType<PaperComboBox>().First(s => s.Visible).Height >= home.LogicalToDeviceUnits(46), "宽页开关和下拉行增高");
        CheckHomeDefaultsHeading(home);
        CheckRows(home);
        Save(home, "general");
        var general = All(home).OfType<PaperScrollPage>().Single(page => page.Visible);
        var settings = All(general).Where(item => item.Visible).ToArray();
        Check(settings.OfType<SectionHeadingCaption>().Any(row => row.Text == UiText.HomePreferences) &&
            settings.OfType<SettingsActionRow>().Any(row => row.Text == UiText.ToggleWatch) &&
            settings.OfType<SettingsStyleOption>().Any() &&
            settings.OfType<SectionHeadingCaption>().Any(row => row.Text == UiText.HomeUpdates),
            "偏好、快捷键、按钮样式和更新直接在通用设置页展示");
        CheckConnectionRows(general);
        var defaults = settings.OfType<SectionHeadingCaption>().Single(row => row.Text == UiText.HomeDefaults);
        int offset = general.PointToClient(defaults.PointToScreen(Point.Empty)).Y + general.CapturePosition().Y;
        if (offset > general.ClientSize.Height)
        {
            general.RestorePosition(new(0, offset / 2, general.DeviceDpi));
            Save(home, "general-preferences");
        }
        general.RestorePosition(new(0, offset, general.DeviceDpi));
        Save(home, "general-defaults");
        SaveEnd(home, "general-updates", settings.OfType<SettingsActionRow>().Single(row => row.Text == UiText.CheckRepair));
        general.RestorePosition(new(0, 0, general.DeviceDpi));
        Click(UiText.ActivityLog);
        Check(All(home).OfType<ActivityLogView>().Single().Visible &&
            !All(home).OfType<Button>().Any(b => b.Visible && b.Text == UiText.Copy), "日志保留正文，没有复制按钮");
        Save(home, "log");
        Click(UiText.DesktopAccount);
        Click(UiText.HomeSettings);
        CheckAccountTabs(home);
        CheckConnectionRows(home);
        CheckRows(home);
        Save(home, "options-desktop");
        SaveEnd(home, "options-desktop-end", Get<SettingsActionRow>("_restoreRow"));
        CheckLoginPage(false);
        // 先像用户一样选定账户。外部会话只在保留期间临时覆盖上一次选择。
        Click("Sidetto-Admin");
        Check(accounts.SelectedSid == "admin", "已选择独立管理员");
        Click(UiText.HomeSettings);
        CheckAccountTabs(home);
        CheckLoginPage(true);
        sessions.ReadChild = () => new(new(9), SessionConnectionState.Disconnected, true, DateTimeOffset.UtcNow);
        accounts.Owner = null;
        Call("RefreshSessionStatus");
        Check(!tile.Enabled && !tile.Watch.Enabled && !Get<Button>("_homeSignOut").Enabled, "未知归属不能重连、观看或注销");
        accounts.Owner = "admin";
        Call("RefreshSessionStatus");
        Check(tile.Enabled && tile.Text == UiText.Reconnect && tile.Watch is { Visible: true, Enabled: true } &&
            Get<Button>("_homeSignOut").Enabled, "已断开可重连或观看对应账户");
        Save(home, "reconnect");
        sessions.ReadChild = () => new(new(9), SessionConnectionState.Active, true, DateTimeOffset.UtcNow) { IsLocked = false };
        typeof(ChildSessionPreviewControl).GetField("_connectionTarget", Hidden)!.SetValue(preview, new SessionId(9));
        typeof(ChildSessionPreviewControl).GetProperty("LoginCompleted")!.SetValue(preview, true);
        var linkState = Get<SessionConnection>("_connection");
        var binding = Get<SessionAccounts>("_accounts").Binding;
        long requestId = Get<ConnectionCoordinator>("_coordinator").Begin(watch: false);
        linkState.Observe(requestId, binding, ready: true, locked: false, watching: false);
        home.UpdateHeaderStatus(RdpPreviewConnectionState.Connected, new(9));
        home.UpdateSessionCommands(true, true);
        Check(home.Text == Sidetto.App.Program.DisplayName && host.Text.Contains(string.Format(UiText.ConnectedSession, 9)),
            "连接状态标题只显示在 RDP 窗口");
        ConnectedResizeCheck.ShowPreview(home, panel);
        Call("RefreshHome");
        var selectedAccountLink = Get<List<HomeLink>>("_accountLinks").Single(link =>
            link.Tag is LoginAccount account && account.Sid == "admin");
        Check(selectedAccountLink.BadgeTone == Color.FromArgb(54, 101, 70),
            "连接状态点随已连接状态显示为绿色");
        Call("RefreshHome");
        Check(host.Visible && home.Visible && host.Owner == null && panel.FindForm() == host && tile.Visible &&
            tile.Text == UiText.HomeEnter && tile.Watch is { Visible: true, Enabled: true } &&
            preview.Handle == handle, "两窗同时显示，可进入或观看，原生句柄不变");
        int previewInset = BronzeWindowFrame.ContentInset(host.DeviceDpi / 96f, false);
        Check(host.Padding == new Padding(previewInset,
                previewInset + host.LogicalToDeviceUnits(WindowCaption.HeightDip), previewInset, previewInset),
            "RDP 窗口保持原四边安全留边与可缩放布局");
        Save(home, "connected");
        CheckWatchBackground(tile);
        Click(UiText.HomeSettings);
        CheckConnectionRows(home);
        CheckHomeMove(home, host, UiText.HomeConnection, () => drawerMeasures);
        Click(UiText.HomeLogin);
        Check(All(home).OfType<InlineCredentialEditor>().Any(editor => editor.Visible), "已连接时打开登录与账户页");
        CheckHomeMove(home, host, UiText.HomeLogin, () => drawerMeasures);
        Click(UiText.HomeDesktop);
        Check(preview.Handle == handle, "平移两个账户设置页后预览句柄保持不变");
        home.TopMost = false;
        host.TopMost = true;
        host.Size = new(1040, 690);
        host.Activate();
        host.MinimizePreview();
        home.SwitchMainView(RdpPreviewConnectionState.Connected);
        Check(host.Parked && !home.Parked && home.Visible, "预览单独最小化，轮询不唤回");
        tile.PerformClick();
        Check(!host.Parked && host.Visible && preview.Handle == handle, "整张卡片可唤回后台画面");
        // 没有真实登录的控件必须拒绝观看，保留保护层。下一次状态变更取消排队中的错误弹窗。
        tile.Watch.PerformClick();
        Check(!home.Watching && Get<bool>("_watchGuard") && preview.LastInputBlockFailure != null &&
            Get<WatchSurface>("_watchSurface").Visible, "隔离未确认时不误报观看成功，并保留本地输入保护层");
        Check(panel.InputHeld && !preview.Enabled, "阻断未确认时 RDP 保持遮挡并禁用输入");
        typeof(ParchmentPreviewForm).GetField("_retryInput", Hidden)!.SetValue(home, null);
        panel.ReleaseInputHold();
        Call("UpdateWatchDisplay", true, true);
        host.Size += new Size(44, 32);
        Program.Settle();
        var surface = Get<WatchSurface>("_watchSurface");
        Check(surface.Visible && surface.FindForm() == host && surface.Width > 0 &&
            surface.RectangleToScreen(surface.ClientRectangle) == PreviewMouseCapture.VisibleBounds(preview), "观看层覆盖实际预览");
        Call("SetDrawerOpen", true, false);
        Check(All(host).Any(item => item.Visible && item.Text == UiText.WatchMode), "观看设置在原生预览窗口");
        Check(All(host).OfType<PaperComboBox>().First(s => s.Visible).Height < host.LogicalToDeviceUnits(46),
            "预览抽屉里的下拉行回到紧凑高度");
        CheckRows(host);
        Save(host, "watch");
        var drawer = All(host).Where(item => item.Visible).ToArray();
        Check(drawer.OfType<SectionHeadingCaption>().Any(item => item.Text == UiText.HomeMore), "连接后的抽屉保留更多入口");
        var resolution = drawer.OfType<PaperComboBox>().Single(item => item.AccessibleName == UiText.RemoteResolution);
        var clipboard = drawer.OfType<SettingsSwitch>().Single(item => item.Text == UiText.ShareClipboard);
        SaveEnd(host, "watch-more", drawer.OfType<SettingsActionRow>().Single(item => item.Text == UiText.HomeGeneral));
        drawer.OfType<SettingsActionRow>().Single(item => item.Text == UiText.HomeSettings).PerformClick();
        var homeResolution = All(home).OfType<PaperComboBox>().Single(x => x.Visible && x.AccessibleName == UiText.RemoteResolution);
        var homeClipboard = All(home).OfType<SettingsSwitch>().Single(x => x.Visible && x.Text == UiText.ShareClipboard);
        Check(homeResolution != resolution && homeClipboard != clipboard && homeClipboard.Checked == clipboard.Checked &&
            homeResolution.ConfirmedItem?.ToString() == resolution.ConfirmedItem?.ToString() && accounts.SelectedSid == "admin",
            "抽屉直达原账户，两套设置同步但不跨窗口移动");
        CheckConnectionRows(home);
        CheckRows(home);
        Save(home, "options");
        SaveEnd(home, "options-end", Get<SettingsActionRow>("_restoreRow"));
        Click(UiText.HomeDesktop);
        linkState.SetWatch(requestId, false);
        Call("UpdateWatchDisplay", false, false);
        host.Close();
        home.SwitchMainView(RdpPreviewConnectionState.Connected);
        Check(!host.Visible && home.Visible && !surface.Visible && !host.IsDisposed, "关画面后轮询不弹回");
        tile.PerformClick();
        Check(host.Visible && preview.Handle == handle, "整张图能重新进入原画面");
        home.SwitchMainView(RdpPreviewConnectionState.Disconnected);
        Check(!host.Visible && home.Visible, "断开后只保留首页");
        Check(SessionWallpaper.CanRestore(key, "admin") && !SessionWallpaper.CanRestore(key, "desktop"), "只记住核验过的账户壁纸");
        var sample = new Bitmap(32, 18);
        using (var canvas = Graphics.FromImage(sample)) canvas.Clear(Color.DarkViolet);
        tile.StoreWallpaper("admin", sample);
        tile.ShowWallpaper("admin");
        sessions.ReadChild = () => null;
        Call("RefreshSessionStatus");
        bool HasSample()
        {
            using var image = new Bitmap(tile.Width, tile.Height);
            tile.DrawToBitmap(image, tile.ClientRectangle);
            var color = image.GetPixel(tile.Width / 2, tile.Height / 5);
            return color.R > 90 && color.B > 140 && color.G < 40;
        }
        Check(HasSample(), "注销后保留上次的壁纸");
        Click(UiText.DesktopAccount);
        Check(!HasSample(), "另一个账户不显示旧壁纸");
        Click("Sidetto-Admin");
        Check(HasSample(), "切回原账户显示其上次的壁纸");
        sessions.ReadChild = () => throw new InvalidOperationException("模拟查询失败");
        Call("RefreshSessionStatus");
        Check(!tile.Enabled && !Get<Button>("_homeSignOut").Enabled && !HasSample(), "查询失败后收回操作并隐藏壁纸");
        sessions.ReadChild = () => null;
        Call("RefreshSessionStatus");
        home.Close();
        Check(home.IsDisposed && host.IsDisposed && preview.IsDisposed, "退出首页同时释放隐藏的预览窗和原生控件");
        return CheckConnectionScenarios(activityLog: false);
    }

    /// <summary>模拟已连接时在同一屏幕平移首页，记录单步耗时，核对预览侧栏没有跟着重排。</summary>
    private static void CheckHomeMove(ParchmentPreviewForm home, Form preview, string title, Func<int> measures)
    {
        Program.Settle(100);
        Rectangle start = home.Bounds, other = preview.Bounds;
        int before = measures();
        double[] elapsed = new double[64];
        SendMessage(home.Handle, 0x0231, 0, 0); // WM_ENTERSIZEMOVE
        try
        {
            for (int i = 0; i < elapsed.Length; i++)
            {
                int offset = Math.Min(i + 1, elapsed.Length - i - 1);
                long tick = Stopwatch.GetTimestamp();
                home.Location = start.Location + new Size(offset * 2, offset);
                home.Update();
                elapsed[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
            }
        }
        finally
        {
            SendMessage(home.Handle, 0x0232, 0, 0); // WM_EXITSIZEMOVE
            home.Location = start.Location;
        }
        Array.Sort(elapsed);
        int p95 = (int)Math.Ceiling(elapsed.Length * 0.95) - 1;
        Console.WriteLine($"{title} 平移 {elapsed.Length} 步，窗口更新 P95 {elapsed[p95]:F2} ms，最大 {elapsed[^1]:F2} ms");
        Check(home.Bounds == start && preview.Bounds == other && before == measures(), $"{title} 仅平移首页，不重排预览侧栏");
    }

    /// <summary>向本次验收的测试窗口发送进入和退出移动循环的消息。</summary>
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    /// <summary>主桌面和独立账户都只提供四个二级标签，在固定宽度下保持单行排列。</summary>
    private static void CheckAccountTabs(Form home)
    {
        var login = All(home).OfType<HomeLink>().Single(link => link.Visible && link.Text == UiText.HomeLogin);
        var tabs = login.Parent!.Controls.OfType<HomeLink>().Where(link => link.Visible &&
            link.Text != UiText.HomeSettings && link.Text != UiText.HomeDesktop).OrderBy(link => link.Left).ToArray();
        Check(tabs.All(tab => tab.Top == login.Top) && tabs.Select(tab => tab.Text).SequenceEqual(
            [UiText.HomeConnection, UiText.HomeLogin, UiText.HomeStartup, UiText.HomeAssistant]),
            "账户设置只有连接设置、登录与账户、启动项、助手四个并排标签");
    }

    /// <summary>检查同一页是否有六个连接选项；通用默认和具体账户都不需要切页查看输入项。</summary>
    private static void CheckConnectionRows(Control page)
    {
        var rows = All(page).Where(row => row.Visible).ToArray();
        Check(new[] { UiText.RemoteResolution, UiText.Scaling }.All(title =>
                rows.OfType<PaperComboBox>().Count(box => box.AccessibleName == title) == 1) &&
            new[] { UiText.KeepAspect, UiText.Mute, UiText.ShareClipboard, UiText.GameMouse }.All(title =>
                rows.OfType<SettingsSwitch>().Count(toggle => toggle.Text == title) == 1),
            "六项连接设置在同一页各出现一次");
    }

    /// <summary>下拉框增高和同一行并排显示样式选项时，实际矩形都不能互相覆盖。</summary>
    private static void CheckRows(Form window)
    {
        foreach (var list in All(window).OfType<SettingsList>().Where(list => list.Visible))
        {
            var rows = list.Controls.Cast<Control>().Where(c => c.Visible).ToArray();
            for (int i = 1; i < rows.Length; ++i)
            for (int j = 0; j < i; ++j)
                if (rows[i].Bounds.IntersectsWith(rows[j].Bounds))
                    throw new InvalidOperationException($"设置行重叠：{rows[j].AccessibleName} {rows[j].Bounds}、{rows[i].Bounds}");
        }
        Console.WriteLine("设置行未重叠");
    }

    /// <summary>四角应透出浅金纸面，不能残留黑边。</summary>
    private static void CheckCorners(Control tile)
    {
        using var bitmap = new Bitmap(tile.Width, tile.Height);
        tile.DrawToBitmap(bitmap, tile.ClientRectangle);
        Color backdrop = bitmap.GetPixel(0, 0);
        foreach (int x in new[] { 0, tile.Width - 1 })
            foreach (int y in new[] { 0, tile.Height - 1 })
                Check(bitmap.GetPixel(x, y).GetBrightness() > .75f &&
                    Math.Abs(bitmap.GetPixel(x, y).GetBrightness() - backdrop.GetBrightness()) < .08f,
                    $"卡片圆角透出相同底纸 {x}, {y}");
        Color image = bitmap.GetPixel(tile.Width / 2, tile.Height / 2);
        Check(Math.Abs(image.GetBrightness() - backdrop.GetBrightness()) > .12f,
            "修整圆角后卡片中央仍显示壁纸");
    }

    /// <summary>对比显示和隐藏观看按钮的同一张壁纸，四个角必须保留原图，按钮内部则应有底色。</summary>
    private static void CheckWatchBackground(SessionTile tile)
    {
        var watch = tile.Watch;
        using var shown = new Bitmap(tile.Width, tile.Height);
        using var hidden = new Bitmap(tile.Width, tile.Height);
        tile.DrawToBitmap(shown, tile.ClientRectangle);
        watch.Visible = false;
        try { tile.DrawToBitmap(hidden, tile.ClientRectangle); }
        finally { watch.Visible = true; }
        foreach (int x in new[] { watch.Left, watch.Right - 1 })
        foreach (int y in new[] { watch.Top, watch.Bottom - 1 })
            Check(ColorDistance(shown.GetPixel(x, y), hidden.GetPixel(x, y)) <= 2, $"观看按钮角外透出壁纸 {x}, {y}");
        int mid = watch.Top + watch.Height / 2;
        Check(Enumerable.Range(watch.Left, watch.Width).Any(x =>
            ColorDistance(shown.GetPixel(x, mid), hidden.GetPixel(x, mid)) > 20), "观看按钮显示在壁纸上");
    }

    /// <summary>验证通用设置里的分组标题与说明共用左边缘，标题宽度足以显示整段文字。</summary>
    private static void CheckHomeDefaultsHeading(Form home)
    {
        SectionHeadingCaption heading = All(home).OfType<SectionHeadingCaption>()
            .Single(item => item.Visible && item.Text == UiText.HomeDefaults);
        SettingsCaption hint = All(home).OfType<SettingsCaption>()
            .Single(item => item.Visible && item.Text == UiText.HomeDefaultsHint);
        int headingTextLeft = heading.PointToScreen(new Point(heading.LogicalToDeviceUnits(PaperFieldSurface.TextInset), 0)).X;
        int hintTextLeft = hint.PointToScreen(Point.Empty).X;
        Check(headingTextLeft == hintTextLeft, "新账户默认项标题与说明左边缘对齐");
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int textWidth = TextRenderer.MeasureText(heading.Text, heading.Font, Size.Empty, flags).Width;
        int availableWidth = heading.ClientSize.Width - 2 * heading.LogicalToDeviceUnits(PaperFieldSurface.TextInset);
        Check(textWidth <= availableWidth, "新账户默认项标题不会被控件宽度截断");
    }

    /// <summary>从合成截图检查可见分组标题底部的留白，跳过滚动区域外的部分。</summary>
    private static void CheckSectionHeadingRules(Form frame, Bitmap pixels)
    {
        int checkedCount = 0;
        foreach (var heading in All(frame).OfType<SectionHeadingCaption>().Where(item => item.Visible))
        {
            int inset = heading.LogicalToDeviceUnits(PaperFieldSurface.TextInset);
            Rectangle strip = heading.RectangleToScreen(Rectangle.FromLTRB(inset,
                heading.Height - heading.LogicalToDeviceUnits(3), heading.Width - inset, heading.Height));
            for (var parent = heading.Parent; parent != null; parent = parent.Parent)
                strip.Intersect(parent.RectangleToScreen(parent.ClientRectangle));
            if (strip.Width < 10 || strip.Height <= 0) continue;
            strip = frame.RectangleToClient(strip);
            for (int y = strip.Top; y < strip.Bottom; ++y)
            {
                int marked = 0;
                for (int x = strip.Left; x < strip.Right; ++x)
                    if (pixels.GetPixel(x, y).R < 224) ++marked;
                if (marked * 2 > strip.Width)
                    throw new InvalidOperationException($"「{heading.Text}」分组标题下出现多余横线：y={y}。");
            }
            ++checkedCount;
        }
        if (checkedCount > 0) Console.WriteLine($"设置分组标题没有额外横线（{checkedCount} 项）");
    }

    /// <summary>活动日志标题由组合控件绘线，单独核对其合成位置，防止右侧说明按钮遮住分隔线。</summary>
    private static void CheckActivityHeadingRule(Form frame, Bitmap pixels)
    {
        foreach (var heading in All(frame).OfType<ActivityLogHeading>().Where(item => item.Visible))
        {
            int inset = heading.LogicalToDeviceUnits(PaperFieldSurface.TextInset);
            int thickness = heading.LogicalToDeviceUnits(1);
            Point origin = frame.PointToClient(heading.PointToScreen(Point.Empty));
            int y = origin.Y + heading.ClientSize.Height - thickness;
            Color expected = Color.FromArgb(203, 187, 162);
            for (int x = inset; x < heading.ClientSize.Width - inset; x++)
            {
                Color actual = pixels.GetPixel(origin.X + x, y);
                if (actual.ToArgb() != expected.ToArgb())
                    throw new InvalidOperationException(
                        $"活动日志标题下的短横线在窗口合成后缺失或断开：" +
                        $"像素 ({origin.X + x},{y}) 为 {actual}。");
            }
            Console.WriteLine("实际窗口中活动日志标题短横线连续可见");
        }
    }

    /// <summary>从主窗实际截图逐像素检查标题线；绘在被米色内容层覆盖的底纸上时这里会失败。</summary>
    private static void CheckHomeHeadingRule(ParchmentPreviewForm home, Bitmap pixels)
    {
        var heading = All(home).OfType<HomePageHeading>().Single(h => h.Visible);
        Rectangle bounds = home.RectangleToClient(heading.RectangleToScreen(heading.ClientRectangle));
        int inset = home.LogicalToDeviceUnits(4);
        var rule = Rectangle.FromLTRB(bounds.Left + inset, bounds.Bottom - home.LogicalToDeviceUnits(1),
            bounds.Right - inset, bounds.Bottom);
        Color expected = Color.FromArgb(215, 196, 164);
        if (rule.IsEmpty || rule.Right > pixels.Width || rule.Bottom > pixels.Height)
            throw new InvalidOperationException($"主页标题短横线的位置无效：{rule}，截图为 {pixels.Size}。");
        for (int y = rule.Top; y < rule.Bottom; y++)
        for (int x = rule.Left; x < rule.Right; x++)
            if (pixels.GetPixel(x, y).ToArgb() != expected.ToArgb())
                throw new InvalidOperationException(
                    $"主页标题下的短横线没有画在最上层：像素 ({x},{y}) 为 {pixels.GetPixel(x, y)}，预期 {expected}。");
        Console.WriteLine("主页标题下的短横线逐像素可见");
    }

    /// <summary>检查主页容器只向左右下方贴到铜框内沿，顶部保持原来的标题栏下边界；RDP 仍使用安全边距。</summary>
    private static void CheckHomeSurfaceEdges(ParchmentPreviewForm home, Control paper, string image, Color backdrop)
    {
        int rim = home.LogicalToDeviceUnits(BronzeWindowFrame.RimWidth);
        int inset = BronzeWindowFrame.ContentInset(home.DeviceDpi / 96f, false);
        int titleBottom = inset + home.LogicalToDeviceUnits(WindowCaption.HeightDip);
        Check(home.Padding == new Padding(0, titleBottom, 0, 0),
            "主页顶部位置不变，米色容器扩到窗口客户区");
        Check(paper.Bounds == new Rectangle(0, titleBottom,
                home.ClientSize.Width, home.ClientSize.Height - titleBottom),
            "主页米色容器按自身边界铺满工作区");
        var content = (Control)typeof(ParchmentPreviewForm).GetField("_contentSurface", Hidden)!.GetValue(home)!;
        Check(content.Left == paper.LogicalToDeviceUnits(236) &&
            content.Right == paper.ClientSize.Width &&
            content.Bottom == paper.ClientSize.Height - rim,
            "米色容器保留 v15 的左右尺寸，底边对齐铜框内沿裁切线");
        var body = (Control)typeof(ParchmentPreviewForm).GetField("_homeBody", Hidden)!.GetValue(home)!;
        var bodyBounds = paper.RectangleToClient(body.RectangleToScreen(body.ClientRectangle));
        Check(Math.Abs((bodyBounds.Left + bodyBounds.Right) -
                (content.Left + paper.ClientSize.Width - rim)) <= 2,
            "主页主体在 Region 裁切后的米色容器中水平居中");
        Region clip = paper.Region ?? throw new InvalidOperationException("主页容器没有铜框内沿裁切区域");
        int localY = home.LogicalToDeviceUnits(120);
        Check(!clip.IsVisible(rim - 1, localY) && clip.IsVisible(rim + 1, localY) &&
            !clip.IsVisible(paper.Width - rim, localY) && clip.IsVisible(paper.Width - rim - 2, localY),
            "主页左右溢出由容器 Region 裁掉，内沿内保持可见");
        Check(!clip.IsVisible(paper.Width / 2, paper.Height - rim + 1) &&
            clip.IsVisible(paper.Width / 2, paper.Height - rim - 2),
            "主页底部溢出由容器 Region 裁掉，容器顶部不变");
        float innerRadius = (BronzeWindowFrame.CornerRadius - BronzeWindowFrame.RimWidth) *
            home.DeviceDpi / 96f;
        int bottom = paper.Height - rim - 1;
        int cornerCenter = (int)Math.Ceiling(rim + innerRadius);
        Check(!clip.IsVisible(rim + 1, bottom) &&
            clip.IsVisible(cornerCenter, bottom) &&
            !clip.IsVisible(paper.Width - rim - 2, bottom) &&
            clip.IsVisible(paper.Width - 1 - cornerCenter, bottom),
            "整块主页容器的左下和右下角都按铜框内沿圆弧裁切");

        using var bitmap = new Bitmap(home.ClientSize.Width, home.ClientSize.Height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            nint dc = graphics.GetHdc();
            try { Check(PrintWindow(home.Handle, dc, 1), "仅采集验收窗口"); }
            finally { graphics.ReleaseHdc(dc); }
        }
        Console.WriteLine("已从窗口合成结果截取主页底角，包含分层圆角合成");

        int sideY = paper.Top + home.LogicalToDeviceUnits(100);
        Point[] paperSamples =
        [
            new(rim + 2, sideY),
            new(home.ClientSize.Width - rim - 3, sideY),
            new(home.ClientSize.Width / 2, home.ClientSize.Height - rim - 2),
        ];
        foreach (Point sample in paperSamples)
            Check(bitmap.GetPixel(sample.X, sample.Y).GetBrightness() > .7f,
                $"主页米色纸面铺到铜框内沿 {sample.X}, {sample.Y}（实际 {bitmap.GetPixel(sample.X, sample.Y)}）");

        Color paperPixel = bitmap.GetPixel(home.ClientSize.Width / 2, home.ClientSize.Height - rim - 2);
        Point[] frameSamples =
        [
            new(home.ClientSize.Width / 2, home.ClientSize.Height - rim + 2),
            new(rim - 2, sideY),
            new(home.ClientSize.Width - rim + 1, sideY),
        ];
        foreach (Point sample in frameSamples)
            Check(Math.Abs(bitmap.GetPixel(sample.X, sample.Y).GetBrightness() -
                    paperPixel.GetBrightness()) > .08f,
                $"铜框仍在纸面外侧 {sample.X}, {sample.Y}");

        Point paperOrigin = home.PointToClient(paper.PointToScreen(Point.Empty));
        Point[] containerCorners =
        [
            new(paperOrigin.X + rim + 1, paperOrigin.Y + bottom),
            new(paperOrigin.X + cornerCenter, paperOrigin.Y + bottom),
            new(paperOrigin.X + paper.Width - rim - 2, paperOrigin.Y + bottom),
            new(paperOrigin.X + paper.Width - 1 - cornerCenter, paperOrigin.Y + bottom),
        ];
        Color leftOutside = bitmap.GetPixel(containerCorners[0].X, containerCorners[0].Y);
        Color leftPaper = bitmap.GetPixel(containerCorners[1].X, containerCorners[1].Y);
        Color rightOutside = bitmap.GetPixel(containerCorners[2].X, containerCorners[2].Y);
        Color rightPaper = bitmap.GetPixel(containerCorners[3].X, containerCorners[3].Y);
        Check(Math.Abs(leftOutside.GetBrightness() - leftPaper.GetBrightness()) > .08f &&
            Math.Abs(rightOutside.GetBrightness() - rightPaper.GetBrightness()) > .08f,
            "窗口截图同时显示整块主页容器的两个圆角和外侧铜框");

        using Bitmap screen = new(home.ClientSize.Width, home.ClientSize.Height);
        using (Graphics graphics = Graphics.FromImage(screen))
        {
            graphics.CopyFromScreen(home.PointToScreen(Point.Empty), Point.Empty, screen.Size);
        }
        string screenImage = Path.ChangeExtension(image, ".screen.png");
        screen.Save(screenImage, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"保存实际屏幕合成截图：{screenImage}");
        CheckPaperCorners(screen, home.DeviceDpi / 96f);
        CheckLowerCornerAlpha(screen, BronzeCornerEdges.Coverage, backdrop,
            home.LogicalToDeviceUnits(BronzeWindowFrame.CornerRadius));

        Check(BronzeWindowFrame.ContentInset(home.DeviceDpi / 96f, false) > rim,
            "RDP 预览继续使用大于铜框宽度的圆角安全边距");
    }

    /// <summary>在侧栏左下和纸面右下沿铜框内沿取样，区分整像素硬裁切、露出的暗底和真正的混色。</summary>
    private static void CheckPaperCorners(Bitmap screen, float scale)
    {
        double center = BronzeWindowFrame.CornerRadius * scale;
        double radius = center - BronzeWindowFrame.RimWidth * scale;
        foreach (bool right in new[] { false, true })
        {
            int samples = 0, blended = 0;
            string side = right ? "右" : "左";
            for (int insetY = (int)(center - radius); insetY < center; insetY++)
            for (int insetX = (int)(center - radius); insetX < center; insetX++)
            {
                double dx = center - insetX - .5, dy = center - insetY - .5;
                if (Math.Abs(Math.Sqrt(dx * dx + dy * dy) - radius) > .4) continue;
                int x = right ? screen.Width - 1 - insetX : insetX;
                int y = screen.Height - 1 - insetY;
                int red = screen.GetPixel(x, y).R;
                // 铜面最亮处为 161，侧栏为 232，右侧纸纹为 240–247。两端留出采样误差。
                if (red < 125) throw new InvalidOperationException($"米色内沿{side}下角露出暗底：({x},{y}) R={red}");
                if (red is > 164 and < 224) blended++;
                samples++;
            }
            Check(samples > 0 && blended * 2 >= samples,
                $"米色内沿{side}下角：{blended}/{samples} 个弧线采样点有纸面与铜框的过渡色");
        }
    }

    /// <summary>真实桌面上逐像素检查两个底角的半透明覆盖，避免 PrintWindow 漏掉分层角窗。</summary>
    private static void CheckLowerCornerAlpha(Bitmap screen, Func<int, int, int, int> coverage,
        Color backdrop, int radius)
    {
        int checkedPixels = 0;
        foreach (bool right in new[] { false, true })
        {
            int cornerPixels = 0;
            int maximumError = 0;
            for (int viewY = 0; viewY < radius; viewY++)
            {
                int sourceY = radius - 1 - viewY;
                int dy = radius - sourceY;
                int cut = (int)Math.Ceiling(radius - Math.Sqrt(radius * radius - dy * dy));
                for (int sourceX = 0; sourceX < cut; sourceX++)
                {
                    int alpha = coverage(sourceX, sourceY, radius);
                    if (alpha is < 8 or > 247) continue;
                    int x = right ? screen.Width - 1 - sourceX : sourceX;
                    int y = screen.Height - radius + viewY;
                    Color actual = screen.GetPixel(x, y);
                    Color expected = Blend(BronzeWindowFrame.OuterInk, backdrop, alpha);
                    int error = ColorDistance(actual, expected);
                    if (error > 10)
                        throw new InvalidOperationException(
                            $"主页{(right ? "右" : "左")}下角抗锯齿像素 ({x},{y}) 混合偏差 {error}：{actual}，预期 {expected}，alpha={alpha}");
                    maximumError = Math.Max(maximumError, error);
                    cornerPixels++;
                }
            }
            Check(cornerPixels >= radius / 2,
                $"主页{(right ? "右" : "左")}下角检查了 {cornerPixels} 个半透明像素，最大误差 {maximumError}");
            checkedPixels += cornerPixels;
        }
        Check(checkedPixels >= radius,
            $"两个下角的逐像素合成通过，共检查 {checkedPixels} 个边缘像素");
    }

    /// <summary>按窗口像素的透明度计算桌面上应当显示的合成颜色。</summary>
    private static Color Blend(Color foreground, Color background, int alpha)
    {
        int channel(int top, int bottom) => (top * alpha + bottom * (255 - alpha) + 127) / 255;
        return Color.FromArgb(channel(foreground.R, background.R),
            channel(foreground.G, background.G), channel(foreground.B, background.B));
    }

    /// <summary>取三个颜色通道中最大的绝对偏差。</summary>
    private static int ColorDistance(Color left, Color right) =>
        Math.Max(Math.Abs(left.R - right.R),
            Math.Max(Math.Abs(left.G - right.G), Math.Abs(left.B - right.B)));

    /// <summary>只检索本次测试拥有的控件。</summary>
    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(All).Prepend(root);

    /// <summary>让窗口自己绘制客户区，排除屏幕上其他窗口的遮挡。</summary>
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);

    /// <summary>失败时给出可定位的交互阶段。</summary>
    private static void Check(bool pass, string action)
    {
        if (!pass) throw new InvalidOperationException(action);
        Console.WriteLine(action);
    }
}
