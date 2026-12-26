/*
 * 文件职责：在标题栏、首页、系统菜单和快捷键之间共用高级设置入口。
 * 内侧抽屉和外侧铜框使用同一份控件。移动、缩放时保留子页，真正收起时才释放凭据草稿。
 */
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly SettingsArtwork _settingsArt = new();
    private readonly System.Windows.Forms.Timer _drawerMotion = new() { Interval = 10 };
    private Button? _drawerEntry;
    private PaperScrollPage? _drawerChild;
    private PaperScrollPage.Position _overviewPosition;
    private bool _entryWasVisible;
    private readonly Dictionary<Button, PaperScrollPage.Position> _pagePositions = new();
    private SettingsGear? _gear;
    private SettingsWing? _wing;
    private bool _drawerOpen, _placingDrawer;
    private SettingsPlacement _placement;
    private double _motionTime;
    private long _motionTick;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Rectangle, Rectangle> SettingsWorkArea { get; init; } = Screen.GetWorkingArea;

    /// <summary>为 Sidetto 的各个设置子页创建入口。点击时再加载设置行，入口名称同时用作页标题。</summary>
    private SettingsActionRow CreatePreferenceEntry(string title, Action<TableLayoutPanel> populate) =>
        new(title, _bodyFont, (sender, _) => OpenPreferencePage((Button)sender!, populate), disclosure: true);

    /// <summary>选项顺序固定，语言名保留原文，方便在陌生的界面里切换回来。</summary>
    private PaperComboBox BuildLanguageSelector()
    {
        var selector = new PaperComboBox(UiText.Language) { Font = _bodyFont };
        string[] choices = [DisplayLanguage.SystemDefault, DisplayLanguage.Chinese, DisplayLanguage.English];
        selector.Items.AddRange([UiText.WindowsLanguage, "简体中文", "English"]);
        int saved = Array.IndexOf(choices, DisplayLanguage.Read(_settingsKey));
        selector.SelectedIndex = saved;
        selector.ConfirmedItemChanged += (_, _) =>
        {
            int next = selector.SelectedIndex;
            if (next < 0 || next == saved) return;
            if (DisplayLanguage.Save(_settingsKey, choices[next]))
            {
                saved = next;
                if (DisplayLanguage.ChangesInterface(choices[next])) OfferLanguageRestart();
            }
            else
            {
                selector.SelectedIndex = saved;
                PaperDialog.Tell(this, UiText.Language, UiText.LanguageSaveError, error: true);
            }
        };
        return selector;
    }

    /// <summary>选择稍后保留当前窗口。等下拉框处理完本次选择通知，再关闭所属窗口。</summary>
    private void OfferLanguageRestart()
    {
        if (LanguageRestartBusy())
        {
            PaperDialog.Tell(this, UiText.Language, UiText.LanguageBusy);
            return;
        }
        bool connected = UpdateConnectionActive();
        using var prompt = new PaperDialog(Program.DisplayName, UiText.LanguageRestartTitle,
            connected ? UiText.LanguageRestartConnected : UiText.LanguageNextLaunch);
        prompt.AddConfirmation(UiText.RestartNow, UiText.Later);
        if (prompt.ShowDialog(this) == DialogResult.OK && !IsDisposed)
            BeginInvoke(new Action(async () => await RestartForLanguageAsync(connected)));
    }

    /// <summary>下载、安装或修改启动项时，保留正在执行的工作。</summary>
    private bool LanguageRestartBusy() => _preparingUpdate || _repairing || _confirmingClose ||
        _changingStartupItems || _updateWindow?.HasAcceptedUpdate == true;

    /// <summary>只有主窗口成功关闭才请求重启。弹窗期间新连入的子会话需要先告知用户断开影响。</summary>
    private async Task RestartForLanguageAsync(bool warnedAboutDisconnect)
    {
        if (IsDisposed || Disposing) return;
        if (LanguageRestartBusy() || (!warnedAboutDisconnect && UpdateConnectionActive()))
        {
            OfferLanguageRestart();
            return;
        }
        _preparingUpdate = true;
        try
        {
            Enabled = false;
            if (_assistant != null) await _assistant.StopAsync();
            await CloseKeepingChildAsync(restartForLanguage: true);
            if (!IsDisposed) PaperDialog.Tell(this, UiText.Language, UiText.LanguageBusy);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException || IsDisplayable(ex))
        {
            if (!IsDisposed) PaperDialog.Tell(this, UiText.RestartFailed, UiText.LanguageRetry, error: true);
        }
        finally
        {
            _preparingUpdate = _exitingForUpdate = false;
            if (!IsDisposed) Enabled = true;
        }
    }

    internal bool LanguageRestartRequested { get; private set; }

    /// <summary>在原侧栏中打开可滚动的偏好页。保留总览的滚动位置和返回时接收焦点的入口。</summary>
    private void OpenPreferencePage(Button entry, Action<TableLayoutPanel> populate)
    {
        if (!_accountHome) LeaveDrawerPage();
        var page = new PaperScrollPage();
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, ColumnCount = 1,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        populate(content);
        page.SetPageContent(content);
        ShowDrawerPage(entry, page);
    }

    private bool _credentialsFromHome, _editorFromCredentials;

    /// <summary>选择账户只是替换表单。返回只回溯用户实际打开的页面。</summary>
    private string BackCaption => _drawerChild switch
    {
        AccountEditor when _editorFromCredentials => UiText.BackCredentials,
        AccountEditor or InlineCredentialEditor when _credentialsFromHome => UiText.BackHome,
        _ => UiText.BackAdvanced
    };

    /// <summary>编辑器返回凭据时直接替换页面；从首页直达的页面关闭侧栏。</summary>
    private void NavigateBack()
    {
        if (_accountHome) { BackHome(); return; }
        if (_drawerChild is AccountEditor && _editorFromCredentials)
            ManageCredentials(_credentialsFromHome ? _loginRow : _credentialsRow, EventArgs.Empty);
        else if (_drawerChild is (AccountEditor or InlineCredentialEditor) && _credentialsFromHome)
            SetDrawerOpen(false, animate: false);
        else LeaveDrawerPage();
    }

    /// <summary>先记下总览的可见区域，再切换页面。列表页在填入全部行后恢复自己的位置。</summary>
    private void ShowDrawerPage(Button entry, PaperScrollPage page, Action? populate = null)
    {
        if (_accountHome) { MountHomeChild(entry, page, populate); return; }
        if (_drawerChild == null)
        {
            _overviewPosition = _overview!.CapturePosition();
            _entryWasVisible = _overview.IsRowVisible(entry);
        }
        else
        {
            // 直接换页，避免短暂显示总览。旧编辑器随即清除密码及撤销缓冲。
            _accountHelp!.Visible = false;
            _drawerChild.Dispose();
        }
        _drawerEntry = entry;
        _drawerChild = page;
        _overview!.Visible = false;
        if (page is InlineCredentialEditor or AccountEditor) page.MountEditor(_drawerPages!);
        else _drawerPages!.Controls.Add(page);
        _drawerTitle!.Text = entry.Text;
        string back = BackCaption;
        _drawerBack!.AccessibleName = back;
        _commandHints.SetToolTip(_drawerBack, back);
        _drawerBack.Visible = true;
        _drawerBack.Focus();
        populate?.Invoke();
        if (_pagePositions.TryGetValue(entry, out var saved)) page.RestorePosition(saved);
    }

    /// <summary>离开子页时释放控件。登录凭据每次重新打开，其他子页在本窗口中记住各自的浏览位置。</summary>
    private void LeaveDrawerPage()
    {
        if (_drawerChild == null || _drawerEntry == null) return;
        if (_accountHome) { GoHome(HomePage.Desktop); return; }
        var entry = _drawerEntry;
        _accountHelp!.Visible = false;
        if (_drawerChild is not (InlineCredentialEditor or AccountEditor)) _pagePositions[entry] = _drawerChild.CapturePosition();
        _drawerChild.Dispose();
        _drawerChild = null;
        _credentialSignOut = null;
        _drawerEntry = null;
        _overview!.Visible = true;
        _drawerTitle!.Text = UiText.Advanced;
        _drawerBack!.Visible = false;
        // 自动滚动会把获得焦点的按钮移到视口边缘，等焦点落定后再还原离开前的距离。
        if (_drawerOpen && _entryWasVisible)
        {
            entry.Focus();
            _overview.RestorePosition(_overviewPosition, entry);
            return;
        }
        // 从首页直达凭据页时，原视口可能根本看不到对应入口，仍从原来的可见行开始导航。
        if (_drawerOpen) FocusOverview();
        else _overview.RestorePosition(_overviewPosition);
    }

    /// <summary>先还原视口确定可见行，再消除 WinForms 自动聚焦带来的滚动偏移。</summary>
    private void FocusOverview()
    {
        _overview!.RestorePosition(_overviewPosition);
        if (!_overview.FocusVisibleRow()) _settingsDrawer!.SelectNextControl(null, true, true, true, true);
        _overview.RestorePosition(_overviewPosition);
    }

    /// <summary>滚动未激活的侧栏后，先把焦点放到可见行，避免 WinForms 在鼠标按下前滚回原来的控件。</summary>
    internal static void PrepareDrawerActivation(Form host, in Message message)
    {
        const int wmActivate = 0x0006;
        if (message.Msg != wmActivate || (message.WParam & 0xffff) == 0 || host.ActiveControl is not { } focus) return;
        var main = host as ParchmentPreviewForm ?? host.Owner as ParchmentPreviewForm ??
            (host as PreviewHostWindow ?? host.Owner as PreviewHostWindow)?.Home;
        if (main is not { _drawerOpen: true }) return;
        var page = main._accountHome ? main._overview : main._drawerChild ?? main._overview;
        if (page is { Visible: true } && page.Contains(focus) && !page.IsRowVisible(focus))
            page.FocusVisibleRow();
    }

    /// <summary>进入装饰页时创建设置按钮的样式预览。</summary>
    private void AddDecorationSettings(TableLayoutPanel content)
    {
        content.Controls.Add(SectionHeading(UiText.ButtonStyle, compact: true));
        content.Controls.Add(BuildStyleOptions());
    }

    /// <summary>把三种实际入口画在并排的单选项里，选中后立即更换标题栏入口。</summary>
    private Control BuildStyleOptions()
    {
        SettingsList group = new() { ColumnCount = 3, RowCount = 1 };
        group.ColumnStyles.Clear();
        DrawerMetrics.Bind(group, () => group.Padding = DrawerMetrics.Space(group, 3, 3, 3, 3));
        foreach (var style in Enum.GetValues<SettingsEntryStyle>())
        {
            group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            var option = new SettingsStyleOption(style, _settingsArt, _labelFont, _drawerArrowFont,
                style == _previewPreferences.EntryStyle, ChangeEntryStyle);
            group.Controls.Add(option, (int)style, 0);
        }
        return group;
    }

    /// <summary>选项只记录用户主动选择的样式，保留当前页面和列表位置。</summary>
    private void ChangeEntryStyle(SettingsEntryStyle style)
    {
        if (!_previewPreferences.SaveEntryStyle(style))
            AppendLog(UiText.StyleSaveError, LogLevel.Warning);
        PositionSettingsDrawer();
    }

    /// <summary>按实测标题宽度在左右画镜像的星和横线，字体过大时优先保留标题。</summary>
    internal static void PaintHeadingStars(object? sender, PaintEventArgs e)
    {
        if (sender is not Label title) return;
        int y = title.Height / 2, r = title.LogicalToDeviceUnits(5);
        int x = (title.Width - TextRenderer.MeasureText(title.Text, title.Font).Width) / 2 - 2 * r;
        if (x < 3 * r) return;
        using SolidBrush gold = new(Color.FromArgb(200, 161, 98));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (int side in new[] { -1, 1 })
        {
            int center = side < 0 ? x : title.Width - x;
            e.Graphics.FillRectangle(gold, side < 0 ? 0 : center + 2 * r, y, x - 2 * r, 1);
            e.Graphics.FillPolygon(gold, new Point[] { new(center, y - r), new(center + 1, y - 1),
                new(center + r, y), new(center + 1, y + 1), new(center, y + r), new(center - 1, y + 1),
                new(center - r, y), new(center - 1, y - 1) });
        }
    }

    /// <summary>以用户最后一次点击为准，快速反向点击时从当前进度折返。</summary>
    private void ToggleSettings(object? sender, EventArgs e)
    {
        SetDrawerOpen(!_drawerOpen);
    }

    /// <summary>首页齿轮打开通用设置，预览齿轮只控制会话抽屉。</summary>
    internal void ToggleFrameSettings(BronzeFramedForm host)
    {
        if (host.IsHomeFrame) GoHome(_homePage == HomePage.General ? HomePage.Desktop : HomePage.General);
        else SetDrawerOpen(!_drawerOpen);
    }

    /// <summary>预览窗口和外展设置页共用关闭快捷键，不回退首页的编辑历史。</summary>
    internal bool HandlePreviewKey(Keys key)
    {
        if (!_accountHome) return HandleSettingsKey(key);
        if (key != Keys.Escape || !_drawerOpen || _resolutionSelector?.DroppedDown == true ||
            _scalingModeSelector?.DroppedDown == true) return false;
        SetDrawerOpen(false);
        return true;
    }

    /// <summary>开始开合前交还游戏指针。发起连接、切换主视图时可立即结束全部动画。</summary>
    private void SetDrawerOpen(bool open, bool animate = true)
    {
        if (_settingsDrawer == null || open && !Enabled || Disposing || IsDisposed) return;
        if (!open && !_drawerOpen && !_drawerMotion.Enabled) return;
        if (_accountHome && !_showingPreview && open) { GoHome(HomePage.General); return; }
        if (_accountHome && open)
        {
            if (_homePage == HomePage.Display) GoHome(HomePage.Desktop);
            HostConnectionOptions(true);
        }
        PreviewOwner.RestorePaintedRim();
        bool restoreFocus = !open && (animate || !_accountHome && (ContainsFocus || _wing?.ContainsFocus == true));
        _drawerOpen = open;
        if (open) ReleasePreviewInput();
        else if (!_accountHome && _drawerChild != null) LeaveDrawerPage();
        else if (_overview!.Visible) _overviewPosition = _overview.CapturePosition();
        if (animate && SystemInformation.IsMenuAnimationEnabled)
        {
            _drawerMotion.Start();
        }
        else _drawerMotion.Stop();
        PositionSettingsDrawer();
        // 首次创建侧页和句柄的时间单独计算，首帧从齿轮原位开始。
        _motionTick = Stopwatch.GetTimestamp();
        if (restoreFocus)
        {
            // 切换设置子页和隐藏控件都可能改变焦点，等布局完成后再交回当前画面。
            PreviewOwner.Activate();
            if (!_accountHome && _centerCard?.Visible == true) _connectButton?.Focus();
            else if (_reconnectSurface?.Visible == true) PreviewOwner.ActiveControl = null;
            else if (_watchGuard) _watchSurface.Focus();
            else if (animate && _desktopReady) ReturnFocusAfterDrawer();
            else _previewPanel.PreviewControl.Focus();
        }
        if (!open) return;
        if (_wing?.Visible == true) _wing.Activate();
        else PreviewOwner.Activate();
        FocusOverview();
    }

    /// <summary>按真实经过时间推进开合动画，忙碌时略过中间帧，抵达终点即停表。</summary>
    private void AdvanceDrawer(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        _motionTime += Stopwatch.GetElapsedTime(_motionTick, now).TotalMilliseconds * (_drawerOpen ? 1 : -1);
        _motionTick = now;
        if (_drawerOpen ? _motionTime >= _placement.Duration : _motionTime <= 0) _drawerMotion.Stop();
        PositionSettingsDrawer();
    }

    /// <summary>跟随窗口移动和 DPI 调整入口。临时隐藏主窗时保留打开状态和当前子页。</summary>
    internal void PositionSettingsDrawer()
    {
        var host = PreviewOwner;
        var settingsButton = host.FrameSettings;
        if (_placingDrawer || !IsHandleCreated || Disposing || IsDisposed || _settingsDrawer == null ||
            settingsButton == null || _workspace == null || _centerCard == null || _drawerTab == null) return;
        _placingDrawer = true;
        try
        {
            if (!host.Visible || host.WindowState == FormWindowState.Minimized || host.Parked)
            {
                _drawerMotion.Stop();
                _gear?.Hide();
                _wing?.Hide();
                return;
            }
            var placement = SettingsPlacement.Measure(host.Bounds, SettingsWorkArea(host.Bounds), host.DeviceDpi,
                host.WindowState == FormWindowState.Maximized, _previewPreferences.EntryStyle);
            if (_placement.Outside != placement.Outside || _placement.Style != placement.Style) _drawerMotion.Stop();
            _placement = placement;
            if (!_drawerMotion.Enabled) _motionTime = _drawerOpen ? placement.Duration : 0;
            var frame = placement.Frame(_motionTime);
            bool outside = placement.Outside && (_drawerOpen || frame.Reveal > 0);
            bool inside = !placement.Outside && _drawerOpen;
            if (outside)
            {
                _wing ??= new SettingsWing(_settingsDrawer.BackColor, HandlePreviewKey, () => SetDrawerOpen(false));
                _wing.UseResizeFrame(host.ResizingFrame);
                _wing.Place(host, placement.Wing, frame.Reveal);
            }
            PlacePage(outside, inside);
            settingsButton.Visible = placement.Style == SettingsEntryStyle.Standard;
            if (settingsButton.Visible) _gear?.Hide();
            else
            {
                if (_gear == null)
                {
                    _gear = new SettingsGear(_settingsArt, ToggleSettings);
                    _commandHints.SetToolTip(_gear, UiText.Advanced);
                }
                _gear.Place(outside && placement.Travel > 0 ? _wing! : host, frame.Bounds, placement.Style, frame.Angle);
            }
        }
        finally { _placingDrawer = false; }
    }

    /// <summary>只在内外切换时更换父控件。原生预览一直留在主窗内，只有首页会给内侧抽屉让出宽度。</summary>
    private void PlacePage(bool outside, bool inside)
    {
        Panel drawer = _settingsDrawer!;
        Panel workspace = _workspace!;
        Control parent = outside ? _wing! : workspace;
        var page = _accountHome ? _overview! : _drawerChild ?? _overview!;
        var position = drawer.Parent != parent && page.Visible ? page.CapturePosition() : default;
        if (!inside && !outside) drawer.Visible = false;
        if (drawer.Parent != parent)
        {
            var focus = !PreviewOwner.MovingFrame && drawer.ContainsFocus ? drawer.FindForm()?.ActiveControl : null;
            drawer.Parent = parent;
            drawer.BringToFront();
            drawer.Padding = DrawerMetrics.Space(drawer, 18, outside ? 18 : 8, 18, 12);
            drawer.Invalidate();
            if (focus != null && (inside || outside)) focus.Focus();
        }
        if (!outside) _wing?.Hide();
        if (_accountHome && !outside && !inside) HostConnectionOptions(false);
        if (inside || outside)
        {
            int width = Math.Min(workspace.Width, workspace.LogicalToDeviceUnits(348));
            drawer.Bounds = outside ? _wing!.DisplayRectangle : new(workspace.Width - width, 0, width, workspace.Height);
            if (!drawer.Visible)
            {
                drawer.Visible = true;
                drawer.BringToFront();
            }
        }
        _drawerTab!.Visible = inside;
        if (inside)
        {
            _drawerTab.PlaceAt(drawer);
            _drawerTab.BringToFront();
            if (!_accountHome)
            {
                _centerCard!.Dock = DockStyle.Left;
                _centerCard.Width = drawer.Left;
            }
        }
        else if (!_accountHome) _centerCard!.Dock = DockStyle.Fill;
        // 预览和重连底色都铺满工作区，进度文字和取消按钮居中排在侧栏左边。
        if (_reconnectSurface != null)
            _reconnectSurface.Padding = new Padding(0, 0, inside ? drawer.Width : 0, 0);
        if (inside || outside) page.RestorePosition(position);
    }
}
