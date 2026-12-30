/*
 * 文件职责：主窗右侧有空间时，接纳原有的高级设置面板，绘制古铜边框和两枚铰链。
 * 伸展过程只改变窗口的裁切范围，内部控件始终按完整宽度排版，输入框和滚动页沿用原实例。
 */
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Sidetto.App;

internal sealed class SettingsWing : Form
{
    private readonly Func<Keys, bool> _handleKeys;
    private readonly Color _paperColor;
    private BronzeCornerEdges? _edges;
    private BronzeCornerEdges.CornerWindow? _upper, _lower;
    private Bitmap? _hinge;
    private bool _inResizeFrame;
    private int _dpi, _revealed;
    private Size _outline;

    /// <summary>附属窗从首帧开始沿用设置面板的底色，关闭命令和快捷键交给主窗处理。</summary>
    internal SettingsWing(Color paperColor, Func<Keys, bool> handleKeys, Action collapse)
    {
        _paperColor = paperColor;
        _handleKeys = handleKeys;
        Text = UiText.Advanced;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = BronzeWindowFrame.OuterInk;
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            collapse();
        };
    }

    /// <summary>外展设置侧栏时保留原窗口的输入焦点。</summary>
    protected override bool ShowWithoutActivation => true;

    /// <summary>外侧栏有独立的活动窗口，恢复焦点时和主窗内的设置页共用同一规则。</summary>
    protected override void WndProc(ref Message message)
    {
        BronzeFramedForm.PrepareDrawerActivation(this, message);
        base.WndProc(ref message);
    }

    /// <summary>录入全局快捷键或按 Esc 时复用内侧抽屉的键盘处理规则。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        _handleKeys(keyData) || base.ProcessCmdKey(ref msg, keyData);

    /// <summary>按主窗 DPI 定位外框和铰链。动画只露出左起的一部分，完整展开后补齐圆角边缘。</summary>
    internal void Place(Form host, Rectangle bounds, float progress, FrameMoveBatch? move = null)
    {
        // 圆角合成会提前创建句柄，先确定所属窗口和层级，保证侧页显示在主窗口的背板上方。
        if (Owner != host) Owner = host;
        if (TopMost != host.TopMost) TopMost = host.TopMost;
        if (move != null && Visible && !_inResizeFrame && _dpi == host.DeviceDpi &&
            progress == 1 && _revealed == Width && Size == bounds.Size)
        {
            if (Location != bounds.Location) move.Add(this, bounds.Location);
            PlaceTrim(bounds, move);
            return;
        }
        if (Bounds != bounds) Bounds = bounds;
        if (_dpi != host.DeviceDpi || _edges == null)
        {
            ReleaseEdges();
            _dpi = host.DeviceDpi;
            float scale = _dpi / 96f;
            _edges = new BronzeCornerEdges(Handle, scale);
            _hinge = CreateHinge(scale);
            _upper = new(Handle, _hinge);
            _lower = new(Handle, _hinge);
            Padding = new Padding(BronzeWindowFrame.ContentInset(scale, false, SettingsPlacement.WingPaperInset));
            _outline = Size.Empty;
        }
        int width = (int)Math.Round(bounds.Width * progress);
        if (_outline != bounds.Size || _revealed != width)
        {
            _outline = bounds.Size;
            _revealed = width;
            Region outline = _edges.CreateSolidRegion(bounds.Size);
            if (width < bounds.Width) outline.Intersect(new Rectangle(0, 0, width, bounds.Height));
            Region = outline;
        }
        if (!Visible)
        {
            // Show 会尝试恢复上一次的输入焦点。拖边中途重新外展时，保留主窗的鼠标捕获。
            bool deferFocus = _inResizeFrame && Enabled;
            if (deferFocus) Enabled = false;
            try { Show(); }
            finally { if (deferFocus) Enabled = true; }
        }
        if (!_inResizeFrame) PlaceTrim(Bounds);
    }

    /// <summary>拖动时保留设置控件的布局和焦点。纸页、圆角和铰链都由主窗的同一帧显示。</summary>
    internal void UseResizeFrame(bool active)
    {
        if (_inResizeFrame == active || IsDisposed || Disposing) return;
        _inResizeFrame = active;
        if (active) Opacity = 1d / 255;
        if (Visible)
        {
            if (!active) Refresh();
            PlaceTrim(Bounds);
        }
        // 跨过屏幕边缘再展开时，侧窗可能已经排在合成层上方。先补好铰链再显示它下面的铜框。
        if (!active) Opacity = 1;
    }

    /// <summary>按侧栏高度和当前 DPI 计算上方或下方铰链的绘制位置。</summary>
    private Point HingeAt(Point origin, bool lower)
    {
        int offset = (int)(Height * .21);
        return new(origin.X - (int)Math.Round(17 * _dpi / 96d),
            origin.Y + (lower ? Height - offset : offset) - (int)Math.Round(12 * _dpi / 96d));
    }

    /// <summary>同步圆角和铰链的位置与可见性，侧栏完全展开后才显示外侧圆角。</summary>
    private void PlaceTrim(Rectangle bounds, FrameMoveBatch? move = null)
    {
        bool show = Visible && !_inResizeFrame;
        _edges?.Place(bounds, show && _revealed == Width, move);
        _upper?.Place(HingeAt(bounds.Location, false), show && _revealed > 0, move);
        _lower?.Place(HingeAt(bounds.Location, true), show && _revealed > 0, move);
    }

    /// <summary>以外展页左上角为原点，复用平时显示的两枚铰链。</summary>
    internal void PaintHinges(Graphics graphics, Point origin)
    {
        if (_hinge == null) return;
        graphics.DrawImageUnscaled(_hinge, HingeAt(origin, false));
        graphics.DrawImageUnscaled(_hinge, HingeAt(origin, true));
    }

    /// <summary>在独立透明图层绘制连接两扇铜框的横片与转轴，铰链所占的空隙仍可透出桌面。</summary>
    private static Bitmap CreateHinge(float scale)
    {
        Bitmap image = new((int)Math.Ceiling(26 * scale), (int)Math.Ceiling(25 * scale), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(image);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var ink = new Pen(Color.FromArgb(86, 57, 34));
        foreach (Rectangle part in new Rectangle[] { new(1, 5, 24, 15), new(9, 1, 8, 23) })
        {
            using var path = BronzeWindowFrame.Outline(part, 2);
            using LinearGradientBrush light = new(part, Color.White, Color.Black,
                part.Width > part.Height ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal);
            light.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(133, 90, 48), Color.FromArgb(254, 220, 151), Color.FromArgb(156, 101, 50)],
                Positions = [0, .4f, 1],
            };
            g.FillPath(light, path);
            g.DrawPath(ink, path);
        }
        return image;
    }

    /// <summary>让纸面和铜框共用圆心，保留一圈随 DPI 缩放的棕黑细边。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale = _dpi / 96f;
        if (scale <= 0) return;
        // 填色路径以像素边界为基准，左右和上下两侧各保留等宽的金属。
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        BronzeWindowFrame.Paint(e.Graphics, ClientSize, scale, false, Rectangle.Empty, ClientSize.Height,
            _paperColor, SettingsPlacement.WingPaperInset);
    }

    /// <summary>隐藏时一并收起透明图层，防止主窗移到屏幕边缘后桌面上还留下铰链。</summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) PlaceTrim(Bounds);
    }

    /// <summary>更换显示器或销毁附属窗前释放与原句柄关联的合成窗口。</summary>
    private void ReleaseEdges()
    {
        _edges?.Dispose();
        _upper?.Dispose();
        _lower?.Dispose();
        _hinge?.Dispose();
        _hinge = null;
        _edges = null;
        _upper = _lower = null;
    }

    /// <summary>句柄重建后由下一次定位重新创建附属图层。</summary>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        ReleaseEdges();
        base.OnHandleDestroyed(e);
    }
}
