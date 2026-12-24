// 文件职责：绘制账户首页的侧栏、页签与桌面入口。点击和键盘操作仍由原生按钮处理。
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal sealed class HomeLink : PaperCommandButton
{
    internal enum Style { Rail, Tab, Section }
    private readonly Style _style;
    private readonly Font _symbols, _small;
    private string _glyph;
    private bool _active;
    private string _badge = "";
    private Color _tone;

    /// <summary>图标与文字共用一块命中区。页签和二级分类使用同一套键盘反馈。</summary>
    internal HomeLink(string text, Font font, Font symbols, Font small, string icon, EventHandler click, Style style = Style.Rail)
    {
        Text = text;
        Font = font;
        _symbols = symbols;
        _small = small;
        _glyph = icon;
        _style = style;
        UseMnemonic = false;
        Click += click;
        Margin = Padding.Empty;
    }

    /// <summary>仅选中项、状态或图标变化时重画，避免轮询刷新整栏。</summary>
    internal void Mark(bool active, string badge = "", Color tone = default, string? glyph = null)
    {
        glyph ??= _glyph;
        if ((_active, _badge, _tone, _glyph) == (active, badge, tone, glyph)) return;
        (_active, _badge, _tone, _glyph) = (active, badge, tone, glyph);
        AccessibleDescription = badge;
        Invalidate();
    }

    /// <summary>用短下划线标记桌面页签；左栏选中项保留细色条，添加入口只用暖色。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 2 || Height < 2) return;
        int D(int n) => LogicalToDeviceUnits(n);
        Graphics g = e.Graphics;
        // HomeLink 自己绘制文字和选中态，必须先擦回纸面底色。
        // WinForms 的透明按钮不会自动合成父面板；不清理时真实窗口会留下黑色矩形。
        Color backing = BackColor;
        for (Control? parent = Parent; backing.A == 0 && parent != null; parent = parent.Parent)
            backing = parent.BackColor;
        if (backing.A == 0) backing = PaperFieldSurface.Paper;
        g.Clear(backing);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = PaperFieldSurface.Ink;
        var brass = PaperFieldSurface.Brass;
        bool rail = _style == Style.Rail, tab = _style == Style.Tab;
        bool selected = rail && _active && _glyph != "\uE710";
        Color color = !Enabled ? SystemColors.GrayText : selected ? PaperFieldSurface.EditableInk : ink;
        bool hover = Enabled && (ClientRectangle.Contains(PointToClient(MousePosition)) || Focused && ShowFocusCues);
        int offset = rail ? D(4) : 0;
        if (hover || _active && !tab)
        {
            using var brush = new SolidBrush(hover && Capture ? PaperFieldSurface.Pressed : selected
                ? Color.FromArgb(227, 238, 231) : _active && !tab ? PaperFieldSurface.Focus : PaperFieldSurface.Hover);
            using var path = RoundedOutline(new Rectangle(offset, 0, Math.Max(1, Width - offset), Height), D(8));
            g.FillPath(brush, path);
        }
        if (_active && (rail || tab))
        {
            using var accent = new SolidBrush(selected ? color : brass);
            if (tab) g.FillRectangle(accent, D(2), Height - D(2), Width - D(4), D(2));
            else g.FillRectangle(accent, 0, (Height - D(16)) / 2, D(3), D(16));
        }
        var flags = PaperFieldSurface.RowText;
        int left = rail ? D(15) : 0, right = Width - (rail ? D(11) : 0);
        if (_glyph.Length > 0)
        {
            TextRenderer.DrawText(g, _glyph, _symbols, new Rectangle(left, 0, D(19), Height), selected ? color : brass, flags);
            left += D(27);
        }
        if (_badge.Length > 0)
        {
            int w = TextRenderer.MeasureText(g, _badge, _small, Size.Empty, flags & ~TextFormatFlags.EndEllipsis).Width + D(2);
            TextRenderer.DrawText(g, _badge, _small, new Rectangle(right - w, 0, w, Height), _tone, flags);
            right -= w + D(6);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Math.Max(0, right - left), Height), color,
            rail ? flags : flags | TextFormatFlags.HorizontalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}

/// <summary>仅加载 Windows 自带的示意壁纸。没有主题文件时使用内置渐变，不采集桌面。</summary>
internal sealed class SessionTile : PaperCommandButton
{
    private readonly Font _small, _symbols;
    private readonly Dictionary<int, Bitmap?> _pictures = [];
    private readonly Font _action = TheatreTypography.Create(13.5f);
    private int _picture;
    private string _label = "";
    private bool _live;
    internal Button Watch { get; }

    /// <summary>观看模式是独立子按钮，鼠标和键盘都不会触发底下的连接命令。</summary>
    internal SessionTile(Font body, Font small, Font symbols, EventHandler enter, EventHandler watch)
    {
        _small = small;
        _symbols = symbols;
        Font = _action;
        Click += enter;
        ResizeRedraw = true;
        Watch = new PaperCommandButton { Text = UiText.WatchMode, Font = body, ForeColor = Color.White,
            FaceColor = Color.FromArgb(58, 51, 44), Visible = false, UseMnemonic = false };
        Watch.Click += watch;
        Controls.Add(Watch);
    }

    /// <summary>按账户类型和实际子会话编号显示图片与说明。</summary>
    internal void Present(int picture, string action, string label, bool live)
    {
        if ((_picture, Text, _label, _live) == (picture, action, label, live)) return;
        (_picture, Text, _label, _live) = (picture, action, label, live);
        AccessibleName = action;
        AccessibleDescription = label;
        Watch.Visible = live;
        PerformLayout();
        Invalidate();
    }

    /// <summary>根据当前语言的实际字宽放置观看入口。</summary>
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (Watch == null) return;
        int D(int n) => LogicalToDeviceUnits(n);
        int left = Math.Max(D(158), D(68) + TextRenderer.MeasureText(Text, Font).Width);
        Watch.SetBounds(left, Height - D(58), TextRenderer.MeasureText(Watch.Text, Watch.Font).Width + D(32), D(38));
    }

    /// <summary>首次绘制时解码一次，限制缓存尺寸，关闭源文件后再交给绘制线程。</summary>
    private Bitmap? Picture()
    {
        if (_pictures.TryGetValue(_picture, out var image)) return image;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper");
        foreach (string path in new[] { Path.Combine(root, "ThemeC", $"img{_picture}.jpg"), Path.Combine(root, "Windows", "img0.jpg") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var stream = File.OpenRead(path);
                using var source = Image.FromStream(stream);
                int width = Math.Min(1520, source.Width);
                image = new Bitmap(source, width, Math.Max(1, width * source.Height / source.Width));
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException) { }
        }
        return _pictures[_picture] = image;
    }

    /// <summary>按原型的 57% 垂直焦点裁切，底部叠加渐变和白字。连接状态只来自宿主。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Height < 2 || Width < 2) return;
        int D(int n) => LogicalToDeviceUnits(n);
        Graphics g = e.Graphics;
        var state = g.Save();
        using var outline = RoundedOutline(ClientRectangle, D(8));
        g.SetClip(outline, CombineMode.Intersect);
        if (Picture() is { } image)
        {
            float scale = Math.Max(Width / (float)image.Width, Height / (float)image.Height);
            float w = Width / scale, h = Height / scale;
            g.DrawImage(image, ClientRectangle, (image.Width - w) / 2, (image.Height - h) * .57f, w, h, GraphicsUnit.Pixel);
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
        if (!Enabled || ClientRectangle.Contains(PointToClient(MousePosition)))
        {
            using var dim = new SolidBrush(Color.FromArgb(!Enabled ? 94 : Capture ? 52 : 25, 13, 37, 36));
            g.FillRectangle(dim, ClientRectangle);
        }
        int y = Height - D(57);
        var flags = PaperFieldSurface.RowText;
        TextRenderer.DrawText(g, _live ? "\uE7F4" : "\uE72C", _symbols, new Rectangle(D(24), y, D(26), D(38)), Color.White, flags);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(D(54), y, Width - D(70), D(38)), Color.White, flags);
        int left = _live ? Watch.Right + D(6) : D(225);
        TextRenderer.DrawText(g, _label, _small, new Rectangle(left, y, Math.Max(0, Width - left - D(20)), D(38)),
            Color.FromArgb(238, 238, 232), flags | TextFormatFlags.Right);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -6, -6), Color.White, Color.Black);
        g.Restore(state);
    }

    /// <summary>随窗体归还字体和缓存位图。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var picture in _pictures.Values) picture?.Dispose();
            _pictures.Clear();
            _action.Dispose();
        }
        base.Dispose(disposing);
    }
}
