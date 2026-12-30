/*
 * 文件名称：ParchmentPreviewForm.Frame.cs
 * 文件职责：绘制包住标题栏与 RDP 画面的古铜色窗口边框，管理标题栏布局。
 * 交互约定：账户首页定宽定高；预览窗口保留系统最大化和八个缩放方向。
 * 绘制约定：使用同一套古铜外框几何裁切原生窗口、绘制明暗和排布矩形预览区。
 */

using System.Runtime.InteropServices;

namespace Sidetto.App;

/// <summary>首页与原生预览共用窗口几何、标题栏、拖边合成和任务栏行为。</summary>
internal abstract partial class BronzeFramedForm : Form
{
    protected const int AccountHomeCornerRadiusDip = 16;

    protected abstract IFrameCommands Controller { get; }
    internal virtual bool IsHomeFrame => false;

    /// <summary>滚动未激活的侧栏后，先把焦点放回可见行，再交给 WinForms 处理激活。</summary>
    internal static void PrepareDrawerActivation(Form host, in Message message)
    {
        const int wmActivate = 0x0006;
        if (message.Msg != wmActivate || (message.WParam & 0xffff) == 0 || host.ActiveControl is not { } focus) return;
        (host as BronzeFramedForm ?? host.Owner as BronzeFramedForm)?.Controller?.FocusDrawerRow(focus);
    }

    private bool KeepRendering => !IsHomeFrame && Controller.KeepRendering;
    private SettingsWing? Wing => IsHomeFrame ? null : Controller.DrawerWing;
    private SettingsGear? Gear => IsHomeFrame ? null : Controller.DrawerGear;
    internal bool ResizingFrame => _previewResize != null;
    internal bool MovingFrame => _borderDrag != null || _inSizeMove;
    internal bool Parked => _backgroundWindow is { IsDisposed: false };
    internal Button? FrameSettings;
    protected Panel? FrameContent;
    protected ParchmentArtwork? HomeArtwork;
    protected PaperSurface? _homePaper;
    protected Panel? _settingsDrawer;
    protected DrawerCollapseTab? _drawerTab;
    protected Panel? _workspace;

    private const int WindowCalculateClient = 0x0083;
    private const int WindowHitTest = 0x0084;
    private const int WindowNonClientActivate = 0x0086;
    private const int WindowPositionChanging = 0x0046, WindowPositionChanged = 0x0047;
    private const uint NoSize = 0x0001, NoMove = 0x0002;
    protected const int HitClient = 1, HitCaption = 2;
    private const int HitLeft = 10, HitRight = 11, HitTop = 12, HitTopLeft = 13, HitTopRight = 14;
    private const int HitBottom = 15, HitBottomLeft = 16, HitBottomRight = 17;

    private readonly WindowCaption _caption = new();
    private Button? _minimizeButton, _maximizeButton, _closeButton;
    private Region? _homeContentRegion;
    private (Size Size, int Dpi, bool Maximized, bool NativePreview) _frameGeometry;
    private BronzeCornerEdges? _cornerEdges;
    private bool _inSizeMove;
    private nint _moveMonitor;
    private Rectangle? _drawerMoveArea;
    private FrameMoveBatch? _availableMove;
    private HomeResizeSurface? _homeSurface;
    private bool _homeCaptureFailed;
    private PreviewResizeSurface? _previewResize;
    private PreviewBorderDrag? _borderDrag;
    private bool _previewCaptureFailed;
    private BackgroundPreviewWindow? _backgroundWindow;
    private FormWindowState _lastExpandedState = FormWindowState.Normal;

    /// <summary>连接中的预览使用独立任务栏入口，以便子会话在后台继续出帧。首页沿用系统最小化。</summary>
    internal void MinimizePreview()
    {
        if (!KeepRendering)
        {
            WindowState = FormWindowState.Minimized;
            return;
        }
        if (_backgroundWindow is { IsDisposed: false }) return;
        _backgroundWindow = new BackgroundPreviewWindow(this, () =>
        {
            Controller.PositionSettingsDrawer();
            Controller.PositionWatchSurface();
            Controller.AppendLog(UiText.WindowRestored);
        });
        Controller.DismissShortcut();
        Controller.PositionSettingsDrawer();
        _backgroundWindow.Park();
        Controller.AppendLog(UiText.WindowMinimized);
    }

    /// <summary>标记系统开始移动或调整窗口。等收到实际尺寸变化后，再按当前页面选择绘制方式。</summary>
    protected override void OnResizeBegin(EventArgs e)
    {
        _inSizeMove = true;
        ResetMoveArea();
        _homeCaptureFailed = false;
        _previewCaptureFailed = false;
        base.OnResizeBegin(e);
    }

    /// <summary>用户松开边框后，恢复由宿主绘制的底边和原始纸纹。</summary>
    protected override void OnResizeEnd(EventArgs e)
    {
        EndSizeMove();
        RestorePaintedRim();
        base.OnResizeEnd(e);
    }

    /// <summary>结束或中断拖动时核对最终工作区，避免漏掉拖动期间同一显示器的任务栏变化。</summary>
    private void EndSizeMove()
    {
        if (!_inSizeMove) return;
        _inSizeMove = false;
        ResetMoveArea();
        UpdateMinimumSize();
        if (!IsHomeFrame) Controller.PositionSettingsDrawer();
    }

    /// <summary>显示器、尺寸或 DPI 改变后，下一步按新几何重新读取工作区。</summary>
    private void ResetMoveArea()
    {
        _moveMonitor = 0;
        _drawerMoveArea = null;
    }

    /// <summary>仅在同屏平移时复用工作区。侧栏是否放得下仍按每一步的新坐标判断。</summary>
    internal Rectangle DrawerWorkArea(Func<Rectangle, Rectangle> measure) =>
        _moveMonitor == 0 ? measure(Bounds) : _drawerMoveArea ??= measure(Bounds);

    /// <summary>切换到其他窗口时立即还原真实页面，防止拖动中的旧画面继续覆盖宿主。</summary>
    protected override void OnDeactivate(EventArgs e)
    {
        Controller.ReleasePreviewInput();
        EndSizeMove();
        _borderDrag?.Finish(cancel: false);
        RestorePaintedRim();
        base.OnDeactivate(e);
    }

    /// <summary>页面、抽屉或拖动状态改变时撤下临时图层，并补绘其覆盖的窗框。</summary>
    internal void RestorePaintedRim()
    {
        if (_previewResize is { } preview)
        {
            _previewResize = null;
            try
            {
                Opacity = 1;
                Refresh();
                PlaceCornerEdges();
                Wing?.UseResizeFrame(false);
                // 主窗、侧页和装饰都恢复后，再撤下盖在它们上方的拖动帧。
                Gear?.UseResizeFrame(false);
                DwmFlush();
            }
            finally { preview.Dispose(); }
        }
        if (_homeSurface is { } surface)
        {
            _homeSurface = null;
            // 先恢复已排版的真实控件，再撤走它们上方的拖动画面。
            try
            {
                Opacity = 1;
                PlaceCornerEdges();
                surface.RestoreEntry();
            }
            finally { surface.Dispose(); }
        }
        if (_cornerEdges?.BottomActive != true) return;
        _cornerEdges.HideResizeRim();
        Invalidate(new Rectangle(0, ClientSize.Height - Padding.Bottom, ClientSize.Width, Padding.Bottom));
        Update();
    }

    /// <summary>建立标题栏设置入口和三个窗口按钮，并留出纸面和远程画面共用的空间。</summary>
    protected void BuildWindowFrame()
    {
        if (IsHomeFrame)
        {
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
        }
        _minimizeButton = _caption.CreateButton(UiText.Minimize, "\uE921", (_, _) => MinimizePreview());
        FrameSettings = _caption.CreateButton(IsHomeFrame ? UiText.HomeGeneral : UiText.Advanced, "\uE713", (_, _) => Controller.ToggleFrameSettings(this));
        FrameSettings.Font = Controller.SymbolFont;
        Controller.HintSettings(FrameSettings);
        _maximizeButton = _caption.CreateButton(UiText.Maximize, "\uE922", (_, _) =>
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized);
        _maximizeButton.Visible = !IsHomeFrame;
        _closeButton = _caption.CreateButton(UiText.Close, "\uE8BB", (_, _) => Close());
        _closeButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(165, 58, 48);
        Controls.AddRange([FrameSettings, _minimizeButton, _maximizeButton, _closeButton]);
        UpdateFrameGeometry();
    }

    /// <summary>在尺寸、缩放或最大化状态改变时更新真实窗形，同时给标题按钮和 RDP 预留内圆弧空间。</summary>
    protected void UpdateFrameGeometry()
    {
        if (!IsHandleCreated || Disposing || IsDisposed) return;
        if (WindowState == FormWindowState.Minimized || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            PlaceCornerEdges();
            return;
        }
        bool maximized = WindowState == FormWindowState.Maximized;
        bool nativePreview = this is PreviewHostWindow || !IsHomeFrame && Visible && Controller.HasNativePreview;
        var geometry = (ClientSize, DeviceDpi, maximized, nativePreview);
        if (geometry == _frameGeometry)
        {
            UpdateFrameContentRegion();
            PlaceCornerEdges();
            return;
        }
        // 设置 Region 和 Padding 都可能触发布局，先记下本次几何以避免重复分配原生区域。
        float scale = DeviceDpi / 96f;
        if (_cornerEdges is null || _frameGeometry.Dpi != DeviceDpi)
        {
            _cornerEdges?.Dispose();
            _cornerEdges = new BronzeCornerEdges(Handle, scale);
        }
        bool frameChanged = nativePreview != _frameGeometry.NativePreview;
        bool fullRedraw = frameChanged || _frameGeometry.Maximized != maximized || _frameGeometry.Dpi != DeviceDpi;
        bool expandedWidth = ClientSize.Width > _frameGeometry.Size.Width;
        _frameGeometry = geometry;
        _cornerEdges.ApplySolidRegion(Handle, ClientSize, maximized, fullRedraw || NeedsFullResizeFrame);
        int frameInset = BronzeWindowFrame.ContentInset(scale, maximized);
        int contentInset = IsHomeFrame
            ? LogicalToDeviceUnits(BronzeWindowFrame.RimWidth)
            : frameInset;
        // 主页只让现有米色容器向左右和下方贴到铜框内沿；顶部仍保持原来的标题栏下边界。
        // RDP 预览继续使用完整 ContentInset，避免改变可缩放画面的安全圆角。
        Padding = new Padding(
            IsHomeFrame ? 0 : contentInset,
            frameInset + LogicalToDeviceUnits(WindowCaption.HeightDip),
            IsHomeFrame ? 0 : contentInset,
            IsHomeFrame ? 0 : contentInset);
        UpdateFrameContentRegion();
        PlaceCornerEdges();
        // 按钮可能先被移到旧圆角裁切范围之外。新窗形生效后重新填满按钮，包括新露出的右端。
        if (expandedWidth)
        {
            _minimizeButton?.Invalidate();
            _maximizeButton?.Invalidate();
            _closeButton?.Invalidate();
        }
    }

    /// <summary>主页内容先铺满工作区，再由与铜框内沿同源的区域裁切；RDP 窗口不使用这个裁切。</summary>
    private void UpdateFrameContentRegion()
    {
        if (!IsHomeFrame || FrameContent == null) return;
        Region next = BronzeWindowFrame.CreateInnerContentRegion(ClientSize, DeviceDpi / 96f, Padding.Top);
        Region? previous = _homeContentRegion;
        _homeContentRegion = next;
        FrameContent.Region = next;
        previous?.Dispose();
    }

    /// <summary>以客户区屏幕原点为基准同步四角，保持拖动、边框绘制和实际显示范围一致。</summary>
    private void PlaceCornerEdges(FrameMoveBatch? move = null)
    {
        if (_cornerEdges is null || !IsHandleCreated) return;
        _cornerEdges.Place(RectangleToScreen(ClientRectangle),
            _homeSurface == null && _previewResize == null && Visible && WindowState == FormWindowState.Normal,
            move);
    }

    /// <summary>平移时同步四角。账户首页和预览窗各自独立，只有拖动预览窗才需要移动其侧栏。</summary>
    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        nint previousMonitor = _moveMonitor;
        UpdateMinimumSize(moving: true);
        // 系统只负责平移宿主。附属窗使用一次提交；消息重入时不能改写正在提交的坐标。
        FrameMoveBatch? move = null;
        if (_moveMonitor != 0 && (previousMonitor == 0 || previousMonitor == _moveMonitor) &&
            WindowState == FormWindowState.Normal && _frameGeometry.Size == ClientSize && _frameGeometry.Dpi == DeviceDpi)
        {
            move = _availableMove ?? new FrameMoveBatch();
            _availableMove = null;
        }
        PlaceCornerEdges(move);
        if (!IsHomeFrame) Controller.PositionSettingsDrawer(move);
        if (move == null) return;
        move.Apply();
        _availableMove = move;
    }

    /// <summary>首页按逻辑尺寸固定，在小屏幕上只收回超出当前工作区的部分。</summary>
    protected void FixHomeSize(Size work)
    {
        Size target = new(Math.Min(work.Width, LogicalToDeviceUnits(1100)), Math.Min(work.Height, LogicalToDeviceUnits(740)));
        if (MinimumSize == target && MaximumSize == target) return;
        MaximumSize = Size.Empty;
        MinimumSize = target;
        MaximumSize = target;
        if (WindowState == FormWindowState.Normal) Size = target;
    }

    /// <summary>从实际窗口所在的显示器读取工作区，随任务栏及显示器配置变化。</summary>
    protected virtual Rectangle FrameWorkArea => Screen.FromHandle(Handle).WorkingArea;

    /// <summary>跨屏时重新计算首页固定尺寸和预览窗的拖动下限。</summary>
    private void UpdateMinimumSize(bool moving = false)
    {
        if (!IsHandleCreated || Disposing || IsDisposed || WindowState == FormWindowState.Minimized) return;
        // Screen.FromHandle 还会查询设备位深。平移只在本次拖动首次移动或换屏时需要完整工作区。
        // DPI 变化和加载仍立即重算。取不到显示器时沿用原来的查询。
        if (moving && _inSizeMove)
        {
            const uint nearest = 2;
            nint monitor = MonitorFromWindow(Handle, nearest);
            if (monitor != 0 && monitor == _moveMonitor) return;
            _moveMonitor = monitor;
            _drawerMoveArea = null;
        }
        Size work = FrameWorkArea.Size;
        if (IsHomeFrame) { FixHomeSize(work); return; }
        Size minimum = WindowSizeMemory.MinimumPreviewSize(DeviceDpi, work);
        if (MinimumSize != minimum) MinimumSize = minimum;
    }

    /// <summary>首屏以窗口实际所在的显示器为准，在读取保存的尺寸前按可用空间收回过大的默认窗口。</summary>
    protected override void OnLoad(EventArgs e)
    {
        UpdateMinimumSize();
        Rectangle work = FrameWorkArea;
        if (WindowState == FormWindowState.Normal && (Width > work.Width || Height > work.Height))
        {
            int width = Math.Min(Width, work.Width), height = Math.Min(Height, work.Height);
            Bounds = new Rectangle(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height);
        }
        base.OnLoad(e);
    }

    /// <summary>随主窗口一起显示或隐藏弧线边缘。</summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) RestorePaintedRim();
        PlaceCornerEdges();
        Controller.PositionSettingsDrawer();
    }

    /// <summary>窗口句柄重建或关闭时释放依附在该句柄上的边缘资源。</summary>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        _inSizeMove = false;
        ResetMoveArea();
        _borderDrag?.Dispose();
        _borderDrag = null;
        _previewResize?.Dispose();
        _previewResize = null;
        Wing?.UseResizeFrame(false);
        _homeSurface?.Dispose();
        _homeSurface = null;
        _cornerEdges?.Dispose();
        _cornerEdges = null;
        _frameGeometry = default;
        base.OnHandleDestroyed(e);
    }

    /// <summary>拖动窗口或切换最大化时，把原生可见区域随实际客户区尺寸一起更新。</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        ResetMoveArea();
        base.OnSizeChanged(e);
        if (!IsHandleCreated) return;
        if (WindowState != FormWindowState.Minimized)
            _lastExpandedState = WindowState;
        else if (KeepRendering && _backgroundWindow is not { IsDisposed: false })
        {
            // 某些桌面管理工具直接设置窗口状态。等本次系统消息结束后把宿主还原到后台。
            BeginInvoke(() =>
            {
                if (Disposing || IsDisposed || !KeepRendering || WindowState != FormWindowState.Minimized) return;
                WindowState = _lastExpandedState;
                MinimizePreview();
            });
        }
        if (WindowState != FormWindowState.Normal) RestorePaintedRim();
        UpdateFrameGeometry();
        Controller.PositionSettingsDrawer();
        // 布局完成后提交已失效的铜边，缩短旧边框停留在新窗口尺寸上的时间。
        if (WindowState == FormWindowState.Normal) Update();
    }

    /// <summary>跨显示器后，以新 DPI 重新计算铜边和标题栏占用的设备像素。</summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        _borderDrag?.Finish(cancel: false);
        ResetMoveArea();
        RestorePaintedRim();
        base.OnDpiChanged(e);
        UpdateMinimumSize();
        UpdateFrameGeometry();
        Controller.PositionSettingsDrawer();
        Invalidate();
    }

    /// <summary>把设置入口排在最小化按钮左边，最大化时同步按钮图形与名称。</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_minimizeButton is null || _maximizeButton is null || _closeButton is null) return;
        int width = LogicalToDeviceUnits(WindowCaption.ButtonWidthDip);
        int edge = BronzeWindowFrame.ContentInset(
            DeviceDpi / 96f, WindowState == FormWindowState.Maximized);
        int height = LogicalToDeviceUnits(WindowCaption.HeightDip);
        int right = ClientSize.Width - edge;
        int minimizeLeft = right - (IsHomeFrame ? 2 : 3) * width;
        FrameSettings?.SetBounds(minimizeLeft - width, edge, width, height);
        _minimizeButton.SetBounds(minimizeLeft, edge, width, height);
        _closeButton.SetBounds(right - width, edge, width, height);
        if (IsHomeFrame) return;
        _maximizeButton.SetBounds(right - 2 * width, edge, width, height);
        bool maximized = WindowState == FormWindowState.Maximized;
        _maximizeButton.Text = maximized ? "\uE923" : "\uE922";
        _maximizeButton.AccessibleName = maximized ? UiText.Restore : UiText.Maximize;
    }

    /// <summary>绘制铜边、标题栏图标与连接状态。Logo 和文字共用标题栏原有的拖动区域。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Disposing || IsDisposed) return;
        int captionInset = BronzeWindowFrame.ContentInset(
            DeviceDpi / 96f, WindowState == FormWindowState.Maximized);
        Rectangle title = Rectangle.FromLTRB(captionInset + LogicalToDeviceUnits(8), captionInset,
            FrameSettings?.Left ?? ClientSize.Width, Padding.Top);
        Rectangle workspace = IsHomeFrame ? Rectangle.Empty : FrameContent?.Bounds ?? Rectangle.Empty;
        BronzeWindowFrame.Paint(e.Graphics, ClientSize, DeviceDpi / 96f, WindowState == FormWindowState.Maximized,
            workspace, title.Bottom, WindowCaption.Background,
            homePaper: IsHomeFrame && FrameContent != null ? Controller.PaintHomePaper : null, artwork: HomeArtwork);
        PaintCaption(e.Graphics, title, !IsHomeFrame && Controller.Watching);
    }

    /// <summary>窗口显示和逐像素验收使用同一套标题和观看标记。</summary>
    internal void PaintCaption(Graphics graphics, Rectangle title, bool watching) =>
        _caption.Paint(this, graphics, title, Controller.CaptionFont, watching ? Controller.SymbolFont : null);

    /// <summary>连接状态改变窗口标题时，只刷新本地标题栏这一条区域。</summary>
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (_backgroundWindow is { IsDisposed: false }) _backgroundWindow.Text = Text;
        if (_homeSurface != null) RestorePaintedRim();
        Invalidate(new Rectangle(0, 0, ClientSize.Width, Padding.Top));
    }

    /// <summary>把完整窗口交给客户区绘制。最大化时只占当前屏幕工作区，避免装饰被屏幕边缘裁掉。</summary>
    internal bool HandleWindowFrameMessage(ref Message message)
    {
        if (IsHomeFrame && (message.Msg == 0x00A3 && message.WParam == HitCaption ||
            message.Msg == 0x0112 && (message.WParam.ToInt64() & 0xfff0) is 0xf000 or 0xf030))
            return true; // 标题栏双击、系统菜单调整大小和最大化。
        if (_borderDrag != null && _borderDrag.HandleMessage(ref message)) return true;
        if (message.Msg == 0x00a1 && NeedsFullResizeFrame && WindowState == FormWindowState.Normal &&
            (int)message.WParam is >= HitLeft and <= HitBottomRight)
        {
            Controller.ReleaseFieldFocus();
            long packedPoint = message.LParam.ToInt64();
            Point start = new(unchecked((short)packedPoint), unchecked((short)(packedPoint >> 16)));
            _previewCaptureFailed = false;
            _borderDrag = new PreviewBorderDrag(this, (int)message.WParam, start);
            Capture = true;
            return true;
        }
        if (message.Msg == 0x0214 && NeedsFullResizeFrame && WindowState == FormWindowState.Normal)
        {
            NativeRect rect = Marshal.PtrToStructure<NativeRect>(message.LParam);
            PresentPreviewSize(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            message.Result = 1;
            return true;
        }
        // 点击自绘标题栏也结束表单输入，再由系统开始移动或调整窗口。
        if (message.Msg == 0x00A1) Controller.ReleaseFieldFocus(); // WM_NCLBUTTONDOWN
        // 定尺寸账户首页没有拖边操作，标题栏平移无需解析两次 WINDOWPOS 或准备缩放图层。
        if (!IsHomeFrame && message.Msg is (WindowPositionChanging or WindowPositionChanged))
        {
            SyncResizeFrame(message);
        }
        if (message.Msg == WindowNonClientActivate)
        {
            // 通知系统更新激活状态。传 -1 保留已由客户区绘制的铜边像素。
            message.Result = DefWindowProc(message.HWnd, message.Msg, message.WParam, -1);
            return true;
        }
        if (message.Msg == WindowCalculateClient)
        {
            // 两种 WM_NCCALCSIZE 参数都以待计算的屏幕矩形开头，只修改这第一个 RECT。
            if (IsZoomed(message.HWnd))
            {
                NativeRect rect = Marshal.PtrToStructure<NativeRect>(message.LParam);
                Rectangle window = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
                Rectangle area = Rectangle.Intersect(window, Screen.FromRectangle(window).WorkingArea);
                if (!area.IsEmpty)
                    Marshal.StructureToPtr(new NativeRect(area), message.LParam, false);
            }
            message.Result = IntPtr.Zero;
            return true;
        }
        if (message.Msg != WindowHitTest) return false;

        // 屏幕左侧或上方的副屏可能使用负坐标，两个分量都必须按有符号短整数解包。
        long packed = message.LParam.ToInt64();
        Point point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
        message.Result = HitTestFrame(point);
        return true;
    }

    /// <summary>远程画面和展开的设置侧栏都需要按新尺寸排版，才能绘制新露出的整片区域。</summary>
    private bool NeedsFullResizeFrame => !IsHomeFrame && (_frameGeometry.NativePreview || _settingsDrawer?.Visible == true);

    /// <summary>按 Windows 的尺寸建议布局真实控件，再一次提交整幅画面。系统继续处理抓手、尺寸限制和取消。</summary>
    private void PresentPreviewSize(Rectangle target)
    {
        if (Bounds == target) return;
        if (_previewCaptureFailed) { Bounds = target; return; }
        try
        {
            if (_previewResize == null)
            {
                if (!IsHomeFrame) Controller.SettleDrawer();
                _previewResize = new PreviewResizeSurface(this);
                _previewResize.Present(this, Gear, Wing);
                // 先显示完整首帧，再隐去正在排版的控件；一个透明度灰阶保留宿主的鼠标命中。
                Opacity = 1d / 255;
                if (Wing?.Visible == true) Wing.UseResizeFrame(true);
                PlaceCornerEdges();
            }
            Bounds = target;
            _previewResize?.Present(this, Gear, Wing);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 内存图或合成层暂时不可用时，交还给不透明的原生预览。
            _previewCaptureFailed = true;
            RestorePaintedRim();
            Bounds = target;
        }
    }

    /// <summary>按实际位置和宽高提交首页整帧。设置抽屉在水平拖边时靠右合成，实时预览沿用原生控件。</summary>
    private void SyncResizeFrame(Message message)
    {
        if (!_inSizeMove || _cornerEdges == null || !Visible || WindowState != FormWindowState.Normal ||
            _frameGeometry.NativePreview || _previewResize != null) return;
        NativePosition next = Marshal.PtrToStructure<NativePosition>(message.LParam);
        bool resized = (next.Flags & NoSize) == 0;
        if (!resized)
        {
            if ((next.Flags & NoMove) == 0 && new Point(next.X, next.Y) != Location) RestorePaintedRim();
            return;
        }
        bool widthChanged = next.Width != _frameGeometry.Size.Width;
        bool heightChanged = next.Height != _frameGeometry.Size.Height;
        if (!widthChanged && !heightChanged) return;
        Point origin = (next.Flags & NoMove) != 0 ? Location : new(next.X, next.Y);
        Rectangle target = new(origin, new Size(next.Width, next.Height));
        PaperSurface? paper = _homePaper;
        Control? drawer = _settingsDrawer?.Visible == true && _settingsDrawer.Parent == _workspace ? _settingsDrawer : null;
        bool unclippedPaper = paper?.Visible == true && !paper.HorizontalScroll.Visible && !paper.VerticalScroll.Visible;
        bool canPresentHome = unclippedPaper && paper!.Controls.Count == 1 && _minimizeButton != null &&
            (drawer == null || !heightChanged);
        if (!_homeCaptureFailed && canPresentHome)
        {
            if (message.Msg != WindowPositionChanging && _homeSurface != null) return;
            try
            {
                _homeSurface ??= new HomeResizeSurface(this, paper!.Controls[0], FrameSettings!.Left, drawer, _drawerTab, Gear);
                if (_homeSurface.Present(target))
                {
                    // 透明度保留一个灰阶，原窗口仍接收系统拖边；旧几何不会透出临时窗的透明圆角。
                    if (Opacity == 1)
                    {
                        Opacity = 1d / 255;
                        PlaceCornerEdges();
                    }
                    return;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // 桌面无法分配临时表面时，本次拖动继续走原来的窗口绘制。
            }
            _homeCaptureFailed = true;
            RestorePaintedRim();
        }
        else if (_homeSurface != null) RestorePaintedRim();
        if (widthChanged)
        {
            if (_cornerEdges.BottomActive) RestorePaintedRim();
            return;
        }
        if (message.Msg == WindowPositionChanging && next.Height < _frameGeometry.Size.Height) return;
        int paperDepth = 0;
        if (unclippedPaper && _settingsDrawer?.Visible == false && paper!.Controls.Count == 1)
        {
            // 首页的表格垂直居中。即使高 DPI 下空白已不足，也不能盖住最后一行按钮。
            int tableHeight = paper.Controls[0].Height;
            int blank = (Math.Min(ClientSize.Height, next.Height) - Padding.Vertical - tableHeight) / 2;
            paperDepth = Math.Clamp(blank, 0, LogicalToDeviceUnits(48));
        }
        _cornerEdges.PlaceVerticalResizeRim(target, paperDepth > 0 ? paper : null, paperDepth);
    }

    /// <summary>尺寸过渡时从两层之间透出的底色，与当前纸页或预览面板相同。</summary>
    private Color ResizeBackingColor => _frameGeometry.NativePreview ? Color.Black : PaperFieldSurface.Paper;
    /// <summary>先判断八向拖边，再判断图标及标题拖动区，其余坐标正常交给客户区和子控件。</summary>
    private int HitTestFrame(Point point)
    {
        if (!IsHomeFrame && WindowState == FormWindowState.Normal)
        {
            int edge = Padding.Left;
            bool left = point.X < edge, right = point.X >= ClientSize.Width - edge;
            bool top = point.Y < edge, bottom = point.Y >= ClientSize.Height - edge;
            if (top) return left ? HitTopLeft : right ? HitTopRight : HitTop;
            if (bottom) return left ? HitBottomLeft : right ? HitBottomRight : HitBottom;
            if (left) return HitLeft;
            if (right) return HitRight;
        }
        return point.Y < Padding.Top ? HitCaption : HitClient;
    }

    /// <summary>由窗体区域决定圆角，避免系统在铜条之外再包一层较小的圆角或强调色。</summary>
    protected void ConfigureFrameCompositor()
    {
        // 不支持这两个 Windows 11 属性的系统返回 HRESULT，客户区自绘仍然有效。
        const int cornerPreference = 33, borderColor = 34;
        int useWindowRegion = 1;
        int hideSystemBorder = unchecked((int)0xfffffffe);
        DwmSetWindowAttribute(Handle, cornerPreference, ref useWindowRegion, sizeof(int));
        DwmSetWindowAttribute(Handle, borderColor, ref hideSystemBorder, sizeof(int));
    }
 
    /// <summary>撤下拖动合成层后再切换内容，防止旧帧覆盖新页面。</summary>
    protected void FinishFrameChange()
    {
        _borderDrag?.Finish(cancel: false);
        RestorePaintedRim();
        UpdateFrameGeometry();
    }

    /// <summary>在原来的显示器和最大化状态下唤回预览。</summary>
    internal void RestoreFrame()
    {
        if (Parked) _backgroundWindow!.ReturnToPreview();
        if (WindowState == FormWindowState.Minimized) WindowState = _lastExpandedState;
    }

    /// <summary>隐藏预览时同步移除它的后台任务栏入口。</summary>
    internal void HideFrame()
    {
        _backgroundWindow?.Dispose();
        _backgroundWindow = null;
        Hide();
    }

    /// <summary>窗口和任务栏入口共用图标，在子控件释放后再释放标题资源。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _backgroundWindow?.Dispose();
            if (FrameContent is { IsDisposed: false }) FrameContent.Region = null;
            _homeContentRegion?.Dispose();
            _homeContentRegion = null;
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _caption.Dispose();
            HomeArtwork?.Dispose();
            HomeArtwork = null;
        }
    }

    /// <summary>表示 Win32 RECT 的四个连续有符号坐标，适用于原位更新客户区边界。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect(Rectangle bounds)
    {
        public int Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom;
    }

    /// <summary>Windows 即将应用的位置和尺寸，坐标以设备像素计。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePosition
    {
        public nint Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    /// <summary>按与 Screen.FromHandle 相同的规则查找窗口所在的显示器。</summary>
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    /// <summary>在 Windows 处理尺寸消息的过程中读取原生最大化标志。</summary>
    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    /// <summary>调用 Windows 的默认激活逻辑，并单独控制非客户区是否重绘。</summary>
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", ExactSpelling = true)]
    private static extern nint DefWindowProc(nint window, int message, nint wParam, nint lParam);

    /// <summary>仅设置窗口外观属性，由桌面合成器负责阴影和屏幕合成。</summary>
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    /// <summary>等待恢复不透明的原生控件提交画面，再撤下拖动期间的显示层。</summary>
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}

internal sealed partial class ParchmentPreviewForm
{
    protected override IFrameCommands Controller => this;
    internal override bool IsHomeFrame => _accountHome;
    private bool _keepPreviewRunning;
    public bool KeepRendering => _keepPreviewRunning;
    internal bool UsesAccountHome => _accountHome;
    public bool HasNativePreview => _centerCard?.Visible == false;
    public bool Watching => _watching;
    public Font CaptionFont => _captionFont;
    public Font SymbolFont => _drawerArrowFont;
    public SettingsWing? DrawerWing => _wing;
    public SettingsGear? DrawerGear => _gear;

    /// <summary>标题按钮的提示跟随各自的窗口。</summary>
    public void HintSettings(Button button) => _commandHints.SetToolTip(button, button.AccessibleName);

    /// <summary>拖边前完成抽屉动画，避免合成两种宽度。</summary>
    public void SettleDrawer()
    {
        if (!_drawerMotion.Enabled) return;
        _drawerMotion.Stop();
        PositionSettingsDrawer();
    }

    /// <summary>主窗口句柄消失后停止快捷键和当前会话通知。</summary>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_registerDesktopKeys) Application.RemoveMessageFilter(this);
        _childShortcut.Stop();
        ReleasePreviewInput();
        _shortcutBanner?.Dispose();
        _shortcutBanner = null;
        UnregisterSessionChanges();
        base.OnHandleDestroyed(e);
    }

    /// <summary>再次启动时回到原预览或正在处理的对话框，保留连接和设置页的状态。</summary>
    internal void RestoreFromLaunch()
    {
        if (_exitingForUpdate) return;
        RestoreFrame();
        if (_updateWindow is { Visible: true }) _updateWindow.Activate();
        else if (!Enabled && OwnedForms.FirstOrDefault(form => form.Modal && form.Visible) is { } dialog) dialog.Activate();
        else Activate();
    }

    /// <summary>先停掉窗口的后台活动，等控件和原生句柄销毁后再释放它们共用的绘图资源。</summary>
    protected override void Dispose(bool disposing)
    {
        if (!disposing || IsDisposed || Disposing)
        {
            base.Dispose(disposing);
            return;
        }
        try
        {
            _remoteControl?.Cancel();
            _coordinator?.Dispose();
            _previewHost?.Dispose();
            _drawerMotion.Dispose();
            _gear?.Dispose();
            _wing?.Dispose();
            _inputTimer.Dispose();
            _shortcutBanner?.Dispose();
            _childShortcut.Stop();
            _gameMouse.Stop();
            _recovery.Cancel();
            _activityLog?.Dispose();
            // ActiveX 关闭时仍可能分派最后一次 WM_PAINT，所有共用的图标和字体都要保留到此处。
            base.Dispose(true);
        }
        finally
        {
            _settingsArt.Dispose();
            _titleFont.Dispose();
            _drawerTitleFont.Dispose();
            _drawerArrowFont.Dispose();
            _captionFont.Dispose();
            _sectionFont.Dispose();
            _bodyFont.Dispose();
            _labelFont.Dispose();
        }
    }

}
