// 文件职责：绘制账户首页的侧栏、页头和页签。点击和键盘操作仍由原生按钮处理。
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal enum HomeIcon { None, Pass, Warning, Error, Desktop, Admin, User, Add, Folder, Log, Settings, Remote }

/// <summary>每个页面只有一个页头。返回键、标题、说明和右侧状态共用下方的内缩线。</summary>
internal sealed class HomePageHeading : Panel
{
    private readonly Button _back;
    internal static readonly Color DefaultRule = Color.FromArgb(215, 196, 164);
    internal Color RuleColor = DefaultRule;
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
        using var rule = new SolidBrush(RuleColor);
        e.Graphics.FillRectangle(rule, inset, Height - thickness, Width - 2 * inset, thickness);
    }
}

internal sealed class HomeLink : PaperCommandButton
{
    internal static readonly Color RailPaper = Color.FromArgb(232, 217, 190);
    internal enum Style { Rail, Group, GroupLabel, Tab, Section }
    private readonly Style _style;
    private readonly Font _symbols, _small;
    private ParchmentArtwork? _artwork;
    private Font? _emphasis;
    private HomeIcon _icon;
    private bool _active;
    private string _badge = "";
    private Color _tone;
    internal bool Expanded { get; private set; } = true;
    internal Color BadgeTone => _tone;

    /// <summary>装扮和强调字体由本窗口持有，不改动原生按钮的选中、焦点和展开状态。</summary>
    internal void SetArtwork(ParchmentArtwork? artwork, Font emphasis)
    {
        _artwork = artwork;
        _emphasis = artwork == null ? null : emphasis;
    }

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

    /// <summary>用短下划线标记桌面页签；左栏选中项使用当前装扮的底色，添加入口只用暖色。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 2 || Height < 2) return;
        int D(int n) => LogicalToDeviceUnits(n);
        Graphics g = e.Graphics;
        PaintBacking(e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        bool aged = _artwork != null;
        var ink = aged ? Color.FromArgb(70, 51, 35) : PaperFieldSurface.Ink;
        var brass = aged ? Color.FromArgb(174, 121, 53) : PaperFieldSurface.Brass;
        bool group = _style == Style.Group, groupLabel = _style == Style.GroupLabel;
        bool rail = _style is Style.Rail or Style.Group or Style.GroupLabel, tab = _style == Style.Tab;
        bool selected = (rail || aged && _style == Style.Section) && _active && _icon != HomeIcon.Add;
        if (aged && tab) ink = _active ? Color.FromArgb(56, 58, 85) : Color.FromArgb(108, 81, 61);
        if (aged && _icon == HomeIcon.Add) ink = Color.FromArgb(115, 73, 34);
        Color color = !Enabled ? SystemColors.GrayText : selected ? Color.FromArgb(255, 247, 221) :
            group || groupLabel ? Color.FromArgb(103, 82, 65) : ink;
        bool hover = !groupLabel && Enabled &&
            (ClientRectangle.Contains(PointToClient(MousePosition)) || Focused && ShowFocusCues);
        int offset = rail ? D(4) : 0;
        if (hover || _active && !tab)
        {
            using var brush = new SolidBrush(LinkBackground(selected, hover, rail));
            var face = new Rectangle(offset, 0, Math.Max(1, Width - offset), Height);
            using var path = RoundedOutline(face, D(8));
            g.FillPath(brush, path);
            // 状态文字、更新箭头和会话标记优先占用右端空间。
            if (selected && rail && _artwork != null && _badge.Length == 0) g.FillPath(_artwork.Ribbon(face), path);
        }
        if (_active && tab)
        {
            using var accent = new SolidBrush(brass);
            int thickness = D(aged ? 3 : 2);
            g.FillRectangle(accent, D(2), Height - thickness, Width - D(4), thickness);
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
            int side = D(22);
            if (_artwork?.PaintIcon(g, _icon, selected, new Rectangle(left, (Height - side) / 2, side, side)) != true)
                PaintIcon(g, left, _icon == HomeIcon.Warning && !selected ? Color.FromArgb(185, 124, 26) :
                    !status.IsEmpty ? status : selected ? color : brass);
            left += D(aged ? 32 : 27);
        }
        if (_badge.Length > 0)
        {
            int w = TextRenderer.MeasureText(g, _badge, _small, Size.Empty, flags & ~TextFormatFlags.EndEllipsis).Width + D(2);
            Color badge = !status.IsEmpty ? status : _tone;
            if (aged && selected && status.IsEmpty) badge = ControlPaint.LightLight(_tone);
            TextRenderer.DrawText(g, _badge, _small, new Rectangle(right - w, 0, w, Height), badge, flags);
            right -= w + D(6);
        }
        var font = selected && rail ? _emphasis ?? Font : Font;
        TextRenderer.DrawText(g, Text, font, new Rectangle(left, 0, Math.Max(0, right - left), Height), color,
            rail ? flags : flags | TextFormatFlags.HorizontalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }

    /// <summary>选中项保留深色底，其余项在悬停时只给纸面轻微着色。</summary>
    private Color LinkBackground(bool selected, bool hover, bool rail)
    {
        if (hover && Capture) return selected ? WindowCaption.Background : PaperFieldSurface.Pressed;
        if (selected)
        {
            if (_artwork == null) return Color.FromArgb(103, 72, 50);
            return hover ? Color.FromArgb(77, 76, 102) : ParchmentArtwork.Indigo;
        }
        if (_active && _style != Style.Tab) return PaperFieldSurface.Focus;
        if (_artwork != null) return Color.FromArgb(43, 178, 130, 68);
        return rail ? SettingsPlacement.WingPaper : PaperFieldSurface.Hover;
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
            case HomeIcon.Remote:
                g.DrawRectangle(pen, 1, 2, 16, 14);
                g.DrawLines(pen, new PointF[] { new(4, 7), new(13, 7), new(10.5f, 4.5f) });
                g.DrawLines(pen, new PointF[] { new(14, 11), new(5, 11), new(7.5f, 13.5f) });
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
