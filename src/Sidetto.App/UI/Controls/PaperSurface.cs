/*
 * 文件名称：PaperSurface.cs
 * 文件职责：绘制未连接首页的米色纸纹和浅金内框。
 * 资源边界：纸纹由代码生成。外框由顶层窗体独立绘制。
 * 布局边界：纸面与远程画面使用同一个框内矩形，切换页面时尺寸保持一致。
 */

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Sidetto.App;

/// <summary>采用可平铺细纹的原创纸面，作为未连接时的背景。</summary>
internal sealed class PaperSurface : Panel
{
    private readonly Bitmap _grain = CreateGrain();
    private readonly TextureBrush _paper;
    private readonly bool _compositeChildren;

    /// <summary>检查详情单独缓冲。折叠时纸面的移动不再逐级通知所有透明状态标签重画。</summary>
    internal sealed class CheckTable : TableLayoutPanel
    {
        /// <summary>复用同一张纸纹，尺寸和标签继承当前主题。</summary>
        internal CheckTable(PaperSurface paper)
        {
            DoubleBuffered = true;
            BackColor = paper.BackColor;
            BackgroundImage = paper._grain;
            BackgroundImageLayout = ImageLayout.Tile;
        }

        /// <summary>只在相邻检查之间画一根内缩线，避免按单元格拼接。</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int inset = LogicalToDeviceUnits(PaperFieldSurface.TextInset);
            int bottom = 0;
            using Pen line = new(Color.FromArgb(226, 216, 197));
            foreach (int height in GetRowHeights())
            {
                bottom += height;
                if (bottom >= ClientSize.Height) break;
                e.Graphics.DrawLine(line, inset, bottom - 1, Width - inset, bottom - 1);
            }
        }
    }

    /// <summary>把中央透明表格的背景和文字合并绘制一次，避免移动表格时同步擦除纸面。</summary>
    internal sealed class BufferedTable : TableLayoutPanel
    {
        private readonly Svg.SvgDocument _frame;
        private Bitmap? _raster, _motif;
        private int _motifWidth;
        /// <summary>当前字号下整幅花纹的基准宽度，由检查表布局随字号和 DPI 一起更新。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal int OrnamentWidth { get; set; } = 500;

        /// <summary>仅缓冲首页的小表，不干预原生远程桌面子窗口的绘制。</summary>
        internal BufferedTable()
        {
            DoubleBuffered = true;
            using Stream stream = typeof(PaperSurface).Assembly.GetManifestResourceStream("Sidetto.App.GiltInnerFrame.svg")
                ?? throw new InvalidDataException(UiText.MissingFrame);
            _frame = Svg.SvgDocument.Open<Svg.SvgDocument>(stream);
        }

        /// <summary>按显示器 DPI 采样角花和菱纹，随内容宽高只延长两条轴上的直线。</summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (Width < 8 || Height < 8) return;
            int motifWidth = Math.Min(Width, OrnamentWidth);
            if (_raster?.Size != ClientSize || _motifWidth != motifWidth)
            {
                Bitmap next = RenderOrnament(ClientSize, motifWidth);
                _raster?.Dispose();
                _raster = next;
                _motifWidth = motifWidth;
            }
            // 透明标签会借用父表的背景。只复制该标签需要的像素，纸纹继续由底层在真实位置平铺。
            Rectangle clip = Rectangle.Intersect(e.ClipRectangle, ClientRectangle);
            if (clip.Width > 0 && clip.Height > 0)
                e.Graphics.DrawImage(_raster, clip, clip, GraphicsUnit.Pixel);
        }

        /// <summary>将角花及两侧直线一次绘制到最终尺寸的透明位图。移动表格和重画行文字时可直接复用。</summary>
        private Bitmap RenderOrnament(Size size, int motifWidth)
        {
            // 折叠只改变高度时直接使用已有角花，避免重新渲染或复制整张源图。
            if (_motif?.Width != motifWidth)
            {
                Bitmap next = _frame.Draw(motifWidth, 0);
                _motif?.Dispose();
                _motif = next;
            }
            using Bitmap? widened = size.Width == motifWidth ? null : RenderHorizontalRails(size.Width, _motif);
            Bitmap rails = widened ?? _motif;
            Bitmap result = new(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using Graphics graphics = Graphics.FromImage(result);
            // 源图上下各 100 个单位包含全部角花，中段只有左右两条金线。
            int cap = Math.Min(size.Height / 2, (int)Math.Ceiling(motifWidth * 100 / _frame.ViewBox.Width));
            int middle = size.Height - cap * 2;
            graphics.DrawImage(rails, new Rectangle(0, 0, size.Width, cap), 0, 0, size.Width, cap, GraphicsUnit.Pixel);
            if (middle > 0) graphics.DrawImage(rails, new Rectangle(0, cap, size.Width, middle),
                0, cap, size.Width, rails.Height - 2 * cap, GraphicsUnit.Pixel);
            graphics.DrawImage(rails, new Rectangle(0, size.Height - cap, size.Width, cap),
                0, rails.Height - cap, size.Width, cap, GraphicsUnit.Pixel);
            return result;
        }

        /// <summary>用原图四分之一及四分之三处的直线填充新增宽度，保留两端方角和中央菱纹的像素比例。</summary>
        private static Bitmap RenderHorizontalRails(int width, Bitmap source)
        {
            int motifWidth = source.Width;
            Bitmap target = new(width, source.Height);
            using Graphics graphics = Graphics.FromImage(target);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            int left = motifWidth / 4, right = motifWidth - left;
            int extra = width - motifWidth, first = extra / 2;
            Copy(0, left, 0, left);
            Copy(left, 1, left, first);
            Copy(left, right - left, left + first, right - left);
            Copy(right, 1, right + first, extra - first);
            Copy(right, left, right + extra, left);
            return target;

            // 等高复制确保相邻纸纹线条逐像素衔接。
            void Copy(int from, int count, int to, int span)
            {
                if (span > 0) graphics.DrawImage(source, new Rectangle(to, 0, span, source.Height),
                    from, 0, count, source.Height, GraphicsUnit.Pixel);
            }
        }

        /// <summary>在首页释放时归还当前 DPI 下的内框位图。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _raster?.Dispose();
                _motif?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>只为折叠登录页合成子窗口。账户首页带裁切的滚动区会让整张纸面反复收到重画请求。</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            const int WsExComposited = 0x02000000;
            var parameters = base.CreateParams;
            if (_compositeChildren) parameters.ExStyle |= WsExComposited;
            return parameters;
        }
    }

    /// <summary>使透明子控件能透出同一张纸纹，并在调整窗口时刷新。</summary>
    /// <param name="compositeChildren">折叠时需要让移动的行和底纹同时呈现；普通页面由各控件自行缓冲。</param>
    internal PaperSurface(bool compositeChildren = false)
    {
        _compositeChildren = compositeChildren;
        _paper = new TextureBrush(_grain);
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(244, 238, 224);
    }

    /// <summary>生成可重复的细颗粒纸纹，小块纹理在每次重绘时沿两个轴平铺。</summary>
    private static Bitmap CreateGrain()
    {
        Bitmap tile = new(96, 96);
        Random random = new(574);
        for (int y = 0; y < tile.Height; y++)
        {
            for (int x = 0; x < tile.Width; x++)
            {
                int tone = random.Next(-4, 4);
                tile.SetPixel(x, y, Color.FromArgb(244 + tone, 238 + tone, 224 + tone));
            }
        }
        return tile;
    }

    /// <summary>复用随页面持有的纹理画刷，仅平铺本次失效区域。透明子控件也会借用这一绘制过程。</summary>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        PaintBlankMargin(e.Graphics, e.ClipRectangle);
    }

    /// <summary>用首页同一份纸纹填充无控件的区域，供页面重绘和拖动期间的临时纸缘共用。</summary>
    internal void PaintBlankMargin(Graphics graphics, Rectangle area) => graphics.FillRectangle(_paper, area);

    /// <summary>正文和窗体内沿在不同坐标系下使用同一张纸纹；平移副本，不改变共用画刷。</summary>
    internal void PaintPath(Graphics graphics, GraphicsPath path, Point origin)
    {
        if (origin.IsEmpty)
        {
            graphics.FillPath(_paper, path);
            return;
        }
        using var translated = (TextureBrush)_paper.Clone();
        translated.TranslateTransform(origin.X, origin.Y);
        graphics.FillPath(translated, path);
    }

    /// <summary>随纸面控件释放平铺位图使用的 GDI 资源。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _paper.Dispose();
            _grain.Dispose();
        }
        base.Dispose(disposing);
    }
}
