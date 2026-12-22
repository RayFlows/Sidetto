// 文件职责：首页的环境检查与登录账户共用固定区域；过渡帧只绘制两张首页图，不触碰凭据编辑器。
using System.Diagnostics;
using System.Drawing.Imaging;

namespace Sidetto.App;

internal sealed class LoginDeck : Panel
{
    internal TableLayoutPanel Accounts { get; } = Page();
    internal TableLayoutPanel Checks { get; } = Page();
    private readonly Slide _slide = new();

    /// <summary>两页各保留一份真实控件，过渡完成后由目标页继续处理点击和键盘。</summary>
    internal LoginDeck(Color paper, Image? grain)
    {
        BackColor = paper;
        Accounts.BackgroundImage = Checks.BackgroundImage = grain;
        Accounts.BackgroundImageLayout = Checks.BackgroundImageLayout = ImageLayout.Tile;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        Controls.AddRange([_slide, Accounts, Checks]);
        Checks.Visible = false;
    }

    /// <summary>上下两行平分空白；中间按原生控件的高度排版。</summary>
    private static TableLayoutPanel Page()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return page;
    }

    /// <summary>两页都按内容测量，切换时标题、操作区和外框保持原位。</summary>
    internal void Fit(int width, int minimum)
    {
        // 卡片按实际列宽换行；先定宽再取高度，避免首次显示时沿用默认的 200 像素。
        Width = width;
        Accounts.Width = Checks.Width = width;
        Accounts.PerformLayout();
        Size proposed = new(width, 0);
        Size = new(width, Math.Max(minimum, Math.Max(Accounts.GetPreferredSize(proposed).Height,
            Checks.GetPreferredSize(proposed).Height)));
    }

    /// <summary>只在用户主动切换且系统允许动画时为首页取样；自动检查、尺寸变化直接到位。</summary>
    internal void ShowChecks(bool expanded, bool animate)
    {
        Control previous = expanded ? Accounts : Checks, next = expanded ? Checks : Accounts;
        _slide.Finish();
        bool play = animate && previous.Visible && IsHandleCreated && Width > 0 && Height > 0 &&
            SystemInformation.IsMenuAnimationEnabled;
        Bitmap? before = play ? Snapshot(previous) : null;
        try
        {
            previous.Visible = false;
            next.Visible = true;
            if (before == null || next.Size != before.Size) return;
            _slide.Start(before, Snapshot(next), expanded);
            before = null;
        }
        finally { before?.Dispose(); }
    }

    /// <summary>绘制屏幕内的一页，不截取桌面或设置侧栏。</summary>
    private static Bitmap Snapshot(Control page)
    {
        var image = new Bitmap(page.Width, page.Height, PixelFormat.Format32bppPArgb);
        try
        {
            page.DrawToBitmap(image, page.ClientRectangle);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private sealed class Slide : Control
    {
        private readonly System.Windows.Forms.Timer _clock = new() { Interval = 15 };
        private Bitmap? _before, _after;
        private long _start;
        private bool _down;

        /// <summary>覆盖层独立双缓冲，每帧只重画这个矩形，不移动控件树。</summary>
        internal Slide()
        {
            Visible = TabStop = false;
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            _clock.Tick += (_, _) =>
            {
                if (Progress >= 1) Finish();
                else Invalidate();
            };
            SizeChanged += (_, _) => { if (_clock.Enabled) Finish(); };
            VisibleChanged += (_, _) => { if (!Visible && _clock.Enabled) Finish(); };
        }

        private double Progress => Math.Min(1, Stopwatch.GetElapsedTime(_start).TotalMilliseconds / 180);

        /// <summary>在目标页上方滑入，计时以实际经过时间为准。</summary>
        internal void Start(Bitmap before, Bitmap after, bool down)
        {
            _before = before;
            _after = after;
            _down = down;
            _start = Stopwatch.GetTimestamp();
            Visible = true;
            _clock.Start();
            Invalidate();
        }

        /// <summary>向下展开检查或向上返回账户，保留尚未覆盖的原页。</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            if (_before == null || _after == null) return;
            double t = Progress;
            int offset = (int)Math.Round(Height * (1 - t * t * (3 - 2 * t)));
            e.Graphics.DrawImageUnscaled(_before, 0, 0);
            e.Graphics.DrawImageUnscaled(_after, 0, _down ? -offset : offset);
        }

        /// <summary>结束或打断过渡即释放图片。</summary>
        internal void Finish()
        {
            _clock.Stop();
            Visible = false;
            _before?.Dispose();
            _after?.Dispose();
            _before = _after = null;
        }

        /// <summary>随首页释放计时器。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Finish(); _clock.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
