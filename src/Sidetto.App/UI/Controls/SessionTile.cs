// 文件职责：绘制账户首页的桌面壁纸、连接与观看入口。
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Sidetto.App;

/// <summary>仅绘制壁纸和会话入口。没有主题文件时使用内置渐变，不采集桌面。</summary>
internal sealed class SessionTile : PaperCommandButton
{
    private readonly Font _small;
    private readonly Bitmap? _defaultImage = SessionWallpaper.ReadDefault();
    private readonly Font _action = TheatreTypography.Create(13.5f);
    private readonly Dictionary<string, Bitmap> _wallpapers = [];
    private Bitmap? _sessionImage;
    private TextureBrush? _cover;
    private TextureBrush? _weave;
    private Font? _brassFont;
    private Rectangle _brassFace, _sessionLabel;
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
        Watch = new WatchButton(this) { Text = UiText.WatchMode, Font = body, ForeColor = Color.White,
            FaceColor = Color.FromArgb(58, 51, 44), Visible = false, UseMnemonic = false,
            TabStop = true, FlatAppearance = { BorderSize = 0, MouseOverBackColor = Color.FromArgb(78, 68, 58),
                MouseDownBackColor = Color.FromArgb(98, 80, 60) } };
        Watch.Click += watch;
        Controls.Add(Watch);
    }

    /// <summary>只切换卡片的材质与字号，保留已加载的账户壁纸、连接状态和两个原生按钮。</summary>
    internal void SetParchment(bool enabled)
    {
        if (enabled == (_weave != null)) return;
        if (enabled)
        {
            using var image = ParchmentArtwork.Load("weave");
            _weave = new TextureBrush(image);
        }
        else
        {
            _weave?.Dispose();
            _weave = null;
        }
        ClearCover();
        var watch = (WatchButton)Watch;
        watch.ForeColor = enabled ? Color.FromArgb(255, 247, 223) : Color.White;
        watch.FaceColor = enabled ? Color.FromArgb(65, 66, 88) : Color.FromArgb(58, 51, 44);
        watch.FlatAppearance.MouseOverBackColor = enabled ? Color.FromArgb(83, 85, 112) : Color.FromArgb(78, 68, 58);
        PerformLayout();
        Invalidate(true);
    }

    /// <summary>按连接状态和实际子会话编号显示图片与说明。</summary>
    internal void Present(string action, string label, bool live, bool existing)
    {
        if ((Text, _label, _live, _existing) == (action, label, live, existing)) return;
        (Text, _label, _live, _existing) = (action, label, live, existing);
        AccessibleName = action;
        AccessibleDescription = label;
        Watch.Visible = true;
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
        if (_weave != null)
        {
            float scale = DeviceDpi / 192f;
            _weave.ResetTransform();
            _weave.ScaleTransform(scale, scale);
            _brassFont ??= new Font(Font.FontFamily, Font.SizeInPoints * (12f / 13.5f), FontStyle.Bold);
            // 零宽度配合 EndEllipsis 得到的是省略后的宽度，必须先测量完整的本地化文案。
            const TextFormatFlags measure = PaperFieldSurface.RowText & ~TextFormatFlags.EndEllipsis;
            int action = TextRenderer.MeasureText(Text, _brassFont, Size.Empty, measure).Width + D(62);
            int watch = TextRenderer.MeasureText(Watch.Text, Watch.Font, Size.Empty, measure).Width + D(58);
            int label = TextRenderer.MeasureText(_label, _small, Size.Empty, measure).Width;
            int gap = D(12), height = D(42), y = Height - D(63);
            // 小工作区的英文入口较长。先收窄左右留白，再分行，给观看按钮保留完整命中区。
            int room = Width - action - gap - watch;
            bool stack = room < D(16);
            int inset = stack ? D(10) : Math.Min(D(22), room / 2);
            _brassFace = new Rectangle(inset, stack ? y - height - D(6) : y,
                Math.Min(action, Width - 2 * inset), height);
            Watch.Padding = new Padding(D(26), 0, 0, 0);
            Watch.SetBounds(stack ? inset : _brassFace.Right + gap, y, Math.Min(watch, Math.Max(1, Width - 2 * inset)), height);
            int right = Width - inset;
            _sessionLabel = right - Watch.Right >= label + D(8)
                ? Rectangle.FromLTRB(Watch.Right + D(8), y, right, y + height)
                : Rectangle.FromLTRB(inset, _brassFace.Top - D(30), right, _brassFace.Top);
            return;
        }
        Watch.Padding = Padding.Empty;
        int left = D(68) + TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        Watch.SetBounds(left, Height - D(58), TextRenderer.MeasureText(Watch.Text, Watch.Font).Width + D(32), D(38));
    }

    /// <summary>移到不同缩放比例的屏幕后，重新按实际字号测量黄铜按钮。</summary>
    protected override void OnFontChanged(EventArgs e)
    {
        _brassFont?.Dispose();
        _brassFont = null;
        base.OnFontChanged(e);
        if (_weave != null) PerformLayout();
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
        if (_weave != null)
        {
            using var shade = new LinearGradientBrush(new Point(0, -1), new Point(0, Height + 1),
                Color.Transparent, Color.Black);
            shade.InterpolationColors = new ColorBlend
            {
                Positions = [0, .35f, .65f, .86f, 1],
                Colors = [Color.FromArgb(0, 37, 40, 63), Color.FromArgb(0, 37, 40, 63),
                    Color.FromArgb(85, 37, 40, 63), Color.FromArgb(194, 31, 36, 62), Color.FromArgb(245, 28, 28, 50)]
            };
            g.FillRectangle(shade, ClientRectangle);
        }
        else
        {
            var bottom = new Rectangle(0, Height / 3, Width, Height - Height / 3 + 1);
            using var shade = new LinearGradientBrush(new Point(0, bottom.Top - 1), new Point(0, bottom.Bottom + 1),
                Color.FromArgb(0, 18, 34, 32), Color.FromArgb(195, 18, 34, 32));
            g.FillRectangle(shade, bottom);
        }
        return new TextureBrush(cover, WrapMode.Clamp);
    }

    /// <summary>只沿按钮共用的圆角轮廓填入壁纸，轮廓外直接透出父容器的纸纹。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Height < 2 || Width < 2) return;
        Graphics g = e.Graphics;
        PaintBacking(e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var outline = RoundedOutline(ClientRectangle, (_weave == null ? 8 : 10) * DeviceDpi / 96f);
        g.FillPath(_cover ??= CreateCover(), outline);
        Point pointer = PointToClient(MousePosition);
        bool hover = ClientRectangle.Contains(pointer) && (_weave == null || !Watch.Bounds.Contains(pointer));
        if (!Enabled || hover)
        {
            using var dim = new SolidBrush(Color.FromArgb(!Enabled ? 94 : Capture ? 52 : 25, 13, 37, 36));
            g.FillPath(dim, outline);
        }
        if (_weave != null && _brassFont != null)
            PaintBrassAction(g, _weave, _brassFont, hover);
        else PaintPlainAction(g);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -6, -6), Color.White, Color.Black);
    }

    /// <summary>默认装扮在壁纸上直接绘制白色图标、连接文字和会话说明。</summary>
    private void PaintPlainAction(Graphics g)
    {
        int D(int n) => LogicalToDeviceUnits(n);
        int y = Height - D(57);
        var flags = PaperFieldSurface.RowText;
        PaintAction(g, D(24), y + D(19), Color.White);
        int textLeft = D(53);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, y, Math.Max(0, Width - textLeft - D(20)), D(38)), Color.White, flags);
        int left = _live ? Watch.Right + D(6) : textLeft + TextRenderer.MeasureText(Text, Font).Width + D(8);
        TextRenderer.DrawText(g, _label, _small, new Rectangle(left, y, Math.Max(0, Width - left - D(20)), D(38)),
            Color.FromArgb(238, 238, 232), flags | TextFormatFlags.Right);
    }

    /// <summary>沿同一圆角轮廓绘制铜面、斜光和织纹；连接命令的点击范围仍是整个桌面。</summary>
    private void PaintBrassAction(Graphics g, TextureBrush weave, Font font, bool hover)
    {
        int D(int n) => LogicalToDeviceUnits(n);
        var face = _brassFace;
        if (face.Width < 2 || face.Height < 2) return;
        using var outline = RoundedOutline(face, D(8));
        Color fill = !Enabled ? Color.FromArgb(191, 180, 158) : !hover ? Color.FromArgb(237, 203, 135) :
            Capture ? Color.FromArgb(219, 184, 115) : Color.FromArgb(248, 219, 155);
        using var metal = new LinearGradientBrush(face, Color.White, fill, 29f)
        {
            InterpolationColors = new ColorBlend
            {
                Positions = [0, .31f, .32f, .88f, .89f, 1],
                Colors = [ControlPaint.Light(fill, .55f), ControlPaint.Light(fill, .19f), fill,
                    ControlPaint.Light(fill, .24f), fill, fill]
            }
        };
        g.FillPath(metal, outline);
        g.FillPath(weave, outline);
        Color ink = Enabled ? Color.FromArgb(56, 44, 40) : Color.FromArgb(104, 94, 83);
        PaintAction(g, face.Left + D(15), face.Y + face.Height / 2, ink);
        TextRenderer.DrawText(g, Text, font, Rectangle.FromLTRB(face.Left + D(44), face.Top, face.Right - D(8), face.Bottom),
            ink, PaperFieldSurface.RowText);
        if (_sessionLabel.Width > 0)
            TextRenderer.DrawText(g, _label, _small, _sessionLabel, Color.FromArgb(255, 244, 216), PaperFieldSurface.RowText | TextFormatFlags.Right);
    }

    /// <summary>换账户、调整大小或释放控件时丢弃上一张合成图。</summary>
    private void ClearCover()
    {
        _cover?.Dispose();
        _cover = null;
    }

    /// <summary>新连接用向右箭头；回到已有子会话用回转箭头。</summary>
    private void PaintAction(Graphics g, int left, int center, Color ink)
    {
        var state = g.Save();
        g.TranslateTransform(left, center);
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(ink, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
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

    /// <summary>沿用原按钮的交互反馈与透明底，仅在羊皮纸装扮下增加观看图形和细金边。</summary>
    private sealed class WatchButton(SessionTile tile) : PaperCommandButton
    {
        /// <summary>以实际按钮高度居中眼睛；图形和文字共享同一点击目标。</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (tile._weave == null || Width < 2 || Height < 2) return;
            Graphics g = e.Graphics;
            float scale = DeviceDpi / 96f;
            using var outline = RoundedOutline(ClientRectangle, 8 * scale);
            g.FillPath(tile._weave, outline);
            using var rim = new Pen(Color.FromArgb(128, 239, 209, 154), scale);
            g.DrawPath(rim, outline);
            var state = g.Save();
            g.TranslateTransform(16 * scale, Height / 2f);
            g.ScaleTransform(scale, scale);
            using var eye = new Pen(Enabled ? Color.FromArgb(245, 219, 164) : SystemColors.GrayText, 1.3f);
            g.DrawBezier(eye, 1, 0, 5, -7, 13, -7, 17, 0);
            g.DrawBezier(eye, 1, 0, 5, 7, 13, 7, 17, 0);
            g.DrawEllipse(eye, 6.5f, -2.5f, 5, 5);
            g.Restore(state);
        }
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
            _brassFont?.Dispose();
            _weave?.Dispose();
            _action.Dispose();
        }
        base.Dispose(disposing);
    }
}
