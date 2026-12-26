// 文件职责：绘制账户首页的侧栏、页头、页签与桌面入口。点击和键盘操作仍由原生按钮处理。
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Sidetto.App;

internal enum HomeIcon { None, Pass, Warning, Error, Desktop, Admin, User, Add, Folder, Log, Settings }

/// <summary>每个页面只有一个页头。返回键、标题、说明和右侧状态共用下方的内缩线。</summary>
internal sealed class HomePageHeading : Panel
{
    private readonly Button _back;
    internal Label Title { get; }
    internal Label Subtitle { get; }
    internal Label Status { get; }

    /// <summary>保留原生标签和返回键的辅助功能，短线属于页头背景，不占用焦点和命中区域。</summary>
    internal HomePageHeading(Font title, Font body, Font arrow, Color ink, Color muted, Action back)
    {
        BackColor = Color.Transparent;
        DoubleBuffered = ResizeRedraw = true;
        Title = Caption(title, ink);
        Subtitle = Caption(body, muted);
        Status = Caption(body, PaperFieldSurface.EditableInk);
        Status.TextAlign = ContentAlignment.MiddleRight;
        _back = new PaperCommandButton { Text = "\uE72B", Font = arrow, AccessibleName = UiText.HomeBack,
            Circular = true, ForeColor = muted };
        _back.Click += (_, _) => back();
        Controls.AddRange([_back, Title, Subtitle, Status]);

        static Label Caption(Font font, Color color) => new() { Font = font, AutoEllipsis = true,
            UseMnemonic = false, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent, Margin = Padding.Empty };
    }

    /// <summary>根据说明、返回入口和状态文字分配标题空间，页签或正文接在页头下方。</summary>
    internal void Arrange(int left, int width, bool showStatus, bool showBack)
    {
        int D(int n) => LogicalToDeviceUnits(n);
        int inset = showBack ? D(40) : 0;
        int badge = showStatus ? TextRenderer.MeasureText(Status.Text, Status.Font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + D(14) : 0;
        SetBounds(left, 0, width, D(Subtitle.Text.Length > 0 ? 105 : 76) + D(1));
        _back.Visible = showBack;
        _back.SetBounds(0, D(28), D(34), D(34));
        Title.SetBounds(inset, D(28), Math.Max(1, width - inset - badge), D(35));
        Subtitle.Visible = Subtitle.Text.Length > 0;
        Subtitle.SetBounds(inset, D(67), Math.Max(1, width - inset), D(25));
        Status.Visible = showStatus;
        Status.SetBounds(width - badge, D(28), badge, D(35));
    }

    /// <summary>沿页头下边缘绘制一条内缩线，宽度随正文变化。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int inset = LogicalToDeviceUnits(4), thickness = LogicalToDeviceUnits(1);
        if (Width <= 2 * inset) return;
        using var rule = new SolidBrush(Color.FromArgb(215, 196, 164));
        e.Graphics.FillRectangle(rule, inset, Height - thickness, Width - 2 * inset, thickness);
    }
}

internal sealed class HomeLink : PaperCommandButton
{
    internal static readonly Color RailPaper = Color.FromArgb(232, 217, 190);
    internal enum Style { Rail, Group, GroupLabel, Tab, Section }
    private readonly Style _style;
    private readonly Font _symbols, _small;
    private HomeIcon _icon;
    private bool _active;
    private string _badge = "";
    private Color _tone;
    internal bool Expanded { get; private set; } = true;
    internal Color BadgeTone => _tone;

    /// <summary>整条组标题都可点击，折叠只影响导航项，不改变右侧页面。</summary>
    internal void ToggleGroup()
    {
        Expanded = !Expanded;
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
    }

    private sealed class GroupAccessibility(HomeLink link) : ControlAccessibleObject(link)
    {
        public override AccessibleRole Role => AccessibleRole.PushButton;
        /// <summary>读屏软件的默认操作与单击标题共用折叠逻辑。</summary>
        public override void DoDefaultAction() => link.PerformClick();
        public override AccessibleStates State => base.State |
            (link.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed);
    }

    private sealed class HeadingAccessibility(HomeLink link) : ControlAccessibleObject(link)
    {
        public override AccessibleRole Role => AccessibleRole.StaticText;
    }

    /// <summary>只有可收起的分组才对外提供按钮和展开状态。</summary>
    protected override AccessibleObject CreateAccessibilityInstance() =>
        _style switch
        {
            Style.Group => new GroupAccessibility(this),
            Style.GroupLabel => new HeadingAccessibility(this),
            _ => base.CreateAccessibilityInstance()
        };

    /// <summary>图标与文字共用一块命中区。页签和二级分类使用同一套键盘反馈。</summary>
    internal HomeLink(string text, Font font, Font symbols, Font small, HomeIcon icon, EventHandler click, Style style = Style.Rail)
    {
        Text = text;
        Font = font;
        _symbols = symbols;
        _small = small;
        _icon = icon;
        _style = style;
        if (style == Style.GroupLabel)
        {
            TabStop = false;
            Cursor = Cursors.Default;
        }
        UseMnemonic = false;
        Click += click;
        Margin = Padding.Empty;
    }

    /// <summary>仅选中项、状态或图标变化时重画，避免轮询刷新整栏。</summary>
    internal void Mark(bool active, string badge = "", Color tone = default, HomeIcon? icon = null)
    {
        var next = icon ?? _icon;
        if ((_active, _badge, _tone, _icon) == (active, badge, tone, next)) return;
        if (_badge != badge) AccessibleDescription = badge;
        (_active, _badge, _tone, _icon) = (active, badge, tone, next);
        Invalidate();
    }

    /// <summary>用短下划线标记桌面页签；左栏选中项用深棕底，添加入口只用暖色。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 2 || Height < 2) return;
        int D(int n) => LogicalToDeviceUnits(n);
        Graphics g = e.Graphics;
        PaintBacking(e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        var ink = PaperFieldSurface.Ink;
        var brass = PaperFieldSurface.Brass;
        bool group = _style == Style.Group, groupLabel = _style == Style.GroupLabel;
        bool rail = _style is Style.Rail or Style.Group or Style.GroupLabel, tab = _style == Style.Tab;
        bool selected = rail && _active && _icon != HomeIcon.Add;
        Color color = !Enabled ? SystemColors.GrayText : selected ? Color.FromArgb(255, 247, 221) :
            group || groupLabel ? Color.FromArgb(103, 82, 65) : ink;
        bool hover = !groupLabel && Enabled &&
            (ClientRectangle.Contains(PointToClient(MousePosition)) || Focused && ShowFocusCues);
        int offset = rail ? D(4) : 0;
        if (hover || _active && !tab)
        {
            using var brush = new SolidBrush(selected ? (hover && Capture ? WindowCaption.Background : Color.FromArgb(103, 72, 50)) :
                hover && Capture ? PaperFieldSurface.Pressed : _active && !tab ? PaperFieldSurface.Focus :
                rail ? SettingsPlacement.WingPaper : PaperFieldSurface.Hover);
            using var path = RoundedOutline(new Rectangle(offset, 0, Math.Max(1, Width - offset), Height), D(8));
            g.FillPath(brush, path);
        }
        if (_active && tab)
        {
            using var accent = new SolidBrush(brass);
            g.FillRectangle(accent, D(2), Height - D(2), Width - D(4), D(2));
        }
        var flags = PaperFieldSurface.RowText;
        int left = rail ? D(15) : 0, right = Width - (rail ? D(11) : 0);
        if (group)
        {
            using var pen = new Pen(brass, 1.5f * DeviceDpi / 96f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            int x = right - D(7), y = Height / 2;
            g.DrawLines(pen, Expanded
                ? new Point[] { new(x - D(5), y - D(2)), new(x, y + D(3)), new(x + D(5), y - D(2)) }
                : new Point[] { new(x - D(2), y - D(5)), new(x + D(3), y), new(x - D(2), y + D(5)) });
            right -= D(22);
        }
        // 叶绿、金穗、酒红分别取自桌上剧团的花饰、金饰和领结。深底只提亮，不改变状态色。
        Color status = _icon switch
        {
            HomeIcon.Pass => selected ? Color.FromArgb(168, 224, 171) : Color.FromArgb(54, 101, 70),
            HomeIcon.Warning => selected ? Color.FromArgb(255, 219, 126) : Color.FromArgb(136, 86, 16),
            HomeIcon.Error => selected ? Color.FromArgb(255, 179, 175) : Color.FromArgb(144, 42, 52),
            _ => Color.Empty
        };
        if (_icon != HomeIcon.None)
        {
            PaintIcon(g, left, _icon == HomeIcon.Warning && !selected ? Color.FromArgb(185, 124, 26) :
                !status.IsEmpty ? status : selected ? color : brass);
            left += D(27);
        }
        if (_badge.Length > 0)
        {
            int w = TextRenderer.MeasureText(g, _badge, _small, Size.Empty, flags & ~TextFormatFlags.EndEllipsis).Width + D(2);
            TextRenderer.DrawText(g, _badge, _small, new Rectangle(right - w, 0, w, Height),
                !status.IsEmpty ? status : _tone, flags);
            right -= w + D(6);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Math.Max(0, right - left), Height), color,
            rail ? flags : flags | TextFormatFlags.HorizontalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
    /// <summary>侧栏使用同一线宽的功能图形，避开不同系统上含义不一的私有区字形。</summary>
    private void PaintIcon(Graphics g, int left, Color ink)
    {
        float scale = DeviceDpi / 96f;
        if (_icon == HomeIcon.Settings)
        {
            TextRenderer.DrawText(g, "\uE713", _symbols, new Rectangle(left, 0, LogicalToDeviceUnits(18), Height), ink,
                PaperFieldSurface.RowText | TextFormatFlags.HorizontalCenter);
            return;
        }
        var saved = g.Save();
        g.TranslateTransform(left, (Height - 18 * scale) / 2);
        g.ScaleTransform(scale, scale);
        using var pen = new Pen(ink, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (_icon)
        {
            case HomeIcon.Pass:
            case HomeIcon.Warning:
            case HomeIcon.Error:
                pen.Width = 1.6f;
                g.DrawEllipse(pen, 1.5f, 1.5f, 15, 15);
                if (_icon == HomeIcon.Pass)
                    g.DrawLines(pen, new PointF[] { new(5, 9), new(8, 12), new(13, 6.5f) });
                else if (_icon == HomeIcon.Warning)
                {
                    pen.Width = 2;
                    g.DrawLine(pen, 9, 5, 9, 9.5f);
                    g.DrawLine(pen, 9, 12.6f, 9, 12.8f);
                }
                else
                {
                    g.DrawLine(pen, 6, 6, 12, 12);
                    g.DrawLine(pen, 6, 12, 12, 6);
                }
                break;
            case HomeIcon.Desktop:
                g.DrawRectangle(pen, 1, 2.5f, 16, 10.5f);
                g.DrawLine(pen, 9, 13, 9, 16);
                g.DrawLine(pen, 5, 16, 13, 16);
                break;
            case HomeIcon.Admin:
                using (var shield = new GraphicsPath())
                {
                    shield.AddLines(new PointF[] { new(2.5f, 4), new(9, 1.5f), new(15.5f, 4) });
                    shield.AddBezier(15.5f, 4, 16, 10, 15, 13, 9, 16.5f);
                    shield.AddBezier(9, 16.5f, 3, 13, 2, 10, 2.5f, 4);
                    g.DrawPath(pen, shield);
                    g.DrawLines(pen, new PointF[] { new(6, 8.5f), new(8.5f, 11), new(12, 7) });
                }
                break;
            case HomeIcon.User:
                g.DrawEllipse(pen, 5.5f, 1.5f, 7, 7);
                g.DrawArc(pen, 2.5f, 10, 13, 12, 180, 180);
                break;
            case HomeIcon.Add:
                g.DrawLine(pen, 2, 9, 16, 9);
                g.DrawLine(pen, 9, 2, 9, 16);
                break;
            case HomeIcon.Folder:
                g.DrawPolygon(pen, new PointF[] { new(1, 3), new(7, 3), new(9, 5), new(17, 5), new(17, 15), new(1, 15) });
                g.DrawLine(pen, 1, 7.5f, 17, 7.5f);
                break;
            case HomeIcon.Log:
                for (int y = 4; y <= 14; y += 5)
                {
                    g.DrawLine(pen, 2, y, 3, y);
                    g.DrawLine(pen, 6, y, 16, y);
                }
                break;
        }
        g.Restore(saved);
    }
}

/// <summary>仅绘制壁纸和会话入口。没有主题文件时使用内置渐变，不采集桌面。</summary>
internal sealed class SessionTile : PaperCommandButton
{
    private readonly Font _small;
    private readonly Bitmap? _defaultImage = SessionWallpaper.ReadDefault();
    private readonly Font _action = TheatreTypography.Create(13.5f);
    private readonly Dictionary<string, Bitmap> _wallpapers = [];
    private Bitmap? _sessionImage;
    private TextureBrush? _cover;
    private string _label = "";
    private bool _live, _existing;
    internal Button Watch { get; }

    /// <summary>观看模式是独立子按钮，鼠标和键盘都不会触发底下的连接命令。</summary>
    internal SessionTile(Font body, Font small, EventHandler enter, EventHandler watch)
    {
        _small = small;
        Font = _action;
        BackColor = Color.Transparent;
        Click += enter;
        ResizeRedraw = true;
        Watch = new PaperCommandButton { Text = UiText.WatchMode, Font = body, ForeColor = Color.White,
            FaceColor = Color.FromArgb(58, 51, 44), Visible = false, UseMnemonic = false,
            TabStop = true, FlatAppearance = { BorderSize = 0, MouseOverBackColor = Color.FromArgb(78, 68, 58),
                MouseDownBackColor = Color.FromArgb(98, 80, 60) } };
        Watch.Click += watch;
        Controls.Add(Watch);
    }

    /// <summary>按连接状态和实际子会话编号显示图片与说明。</summary>
    internal void Present(string action, string label, bool live, bool existing)
    {
        if ((Text, _label, _live, _existing) == (action, label, live, existing)) return;
        (Text, _label, _live, _existing) = (action, label, live, existing);
        AccessibleName = action;
        AccessibleDescription = label;
        Watch.Visible = live;
        PerformLayout();
        Invalidate();
    }

    /// <summary>只展示选中身份自己的壁纸，未连接过或身份未确认时使用系统默认图。</summary>
    internal bool ShowWallpaper(string? sid)
    {
        Bitmap? image = sid == null ? null : _wallpapers.GetValueOrDefault(sid);
        if (!ReferenceEquals(_sessionImage, image))
        {
            _sessionImage = image;
            ClearCover();
            Invalidate();
        }
        return image != null;
    }

    /// <summary>新图准备好后再释放旧图；删除账户时传入空图。</summary>
    internal void StoreWallpaper(string sid, Bitmap? image)
    {
        if (_wallpapers.Remove(sid, out var previous))
        {
            if (_sessionImage == previous) ShowWallpaper(null);
            previous.Dispose();
        }
        if (image != null) _wallpapers.Add(sid, image);
    }

    /// <summary>根据当前语言的实际字宽放置观看入口。</summary>
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (Watch == null) return;
        int D(int n) => LogicalToDeviceUnits(n);
        int left = D(68) + TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        Watch.SetBounds(left, Height - D(58), TextRenderer.MeasureText(Watch.Text, Watch.Font).Width + D(32), D(38));
    }

    /// <summary>壁纸随尺寸变化重新取景；鼠标进出、焦点变化和观看按钮重画时复用已合成的图。</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        ClearCover();
        base.OnSizeChanged(e);
    }

    /// <summary>按 57% 的垂直焦点取景，把壁纸和底部渐变一次合成到卡片尺寸。</summary>
    private TextureBrush CreateCover()
    {
        using var cover = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(cover);
        g.PixelOffsetMode = PixelOffsetMode.Half;
        if ((_sessionImage ?? _defaultImage) is { } image)
        {
            float scale = Math.Max(Width / (float)image.Width, Height / (float)image.Height);
            float w = Width / scale, h = Height / scale;
            using var sampling = new ImageAttributes();
            sampling.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(image, ClientRectangle, (image.Width - w) / 2, (image.Height - h) * .57f, w, h, GraphicsUnit.Pixel, sampling);
        }
        else
        {
            using var fallback = new LinearGradientBrush(ClientRectangle, Color.FromArgb(139, 164, 153), Color.FromArgb(57, 81, 83), 55f);
            g.FillRectangle(fallback, ClientRectangle);
        }
        var bottom = new Rectangle(0, Height / 3, Width, Height - Height / 3 + 1);
        using var shade = new LinearGradientBrush(new Point(0, bottom.Top - 1), new Point(0, bottom.Bottom + 1),
            Color.FromArgb(0, 18, 34, 32), Color.FromArgb(195, 18, 34, 32));
        g.FillRectangle(shade, bottom);
        return new TextureBrush(cover, WrapMode.Clamp);
    }

    /// <summary>只沿按钮共用的圆角轮廓填入壁纸，轮廓外直接透出父容器的纸纹。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Height < 2 || Width < 2) return;
        int D(int n) => LogicalToDeviceUnits(n);
        Graphics g = e.Graphics;
        PaintBacking(e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var outline = RoundedOutline(ClientRectangle, 8 * DeviceDpi / 96f);
        g.FillPath(_cover ??= CreateCover(), outline);
        if (!Enabled || ClientRectangle.Contains(PointToClient(MousePosition)))
        {
            using var dim = new SolidBrush(Color.FromArgb(!Enabled ? 94 : Capture ? 52 : 25, 13, 37, 36));
            g.FillPath(dim, outline);
        }
        int y = Height - D(57);
        var flags = PaperFieldSurface.RowText;
        PaintAction(g, D(24), y + D(19));
        int textLeft = D(53);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, y, Math.Max(0, Width - textLeft - D(20)), D(38)), Color.White, flags);
        int left = _live ? Watch.Right + D(6) : textLeft + TextRenderer.MeasureText(Text, Font).Width + D(8);
        TextRenderer.DrawText(g, _label, _small, new Rectangle(left, y, Math.Max(0, Width - left - D(20)), D(38)),
            Color.FromArgb(238, 238, 232), flags | TextFormatFlags.Right);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -6, -6), Color.White, Color.Black);
    }

    /// <summary>换账户、调整大小或释放控件时丢弃上一张合成图。</summary>
    private void ClearCover()
    {
        _cover?.Dispose();
        _cover = null;
    }

    /// <summary>新连接用向右箭头；回到已有子会话用回转箭头。</summary>
    private void PaintAction(Graphics g, int left, int center)
    {
        var state = g.Save();
        g.TranslateTransform(left, center);
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.White, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (_existing)
        {
            g.DrawArc(pen, 2, -8, 16, 16, 12, 313);
            g.DrawLines(pen, new PointF[] { new(17, -10), new(17, -4), new(11, -4) });
        }
        else
        {
            g.DrawLine(pen, 1, 0, 18, 0);
            g.DrawLines(pen, new PointF[] { new(11, -7), new(18, 0), new(11, 7) });
        }
        g.Restore(state);
    }

    /// <summary>随窗体归还字体和缓存位图。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearCover();
            _defaultImage?.Dispose();
            foreach (var image in _wallpapers.Values) image.Dispose();
            _wallpapers.Clear();
            _sessionImage = null;
            _action.Dispose();
        }
        base.Dispose(disposing);
    }
}
