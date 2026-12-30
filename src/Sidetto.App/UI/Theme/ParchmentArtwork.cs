// 文件职责：保存当前首页的羊皮纸、衬纸、皮纹及蓝金导航图形。默认装扮不加载这些资源。
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal sealed class ParchmentArtwork : IDisposable
{
    private readonly Material _page = new("leaf");
    private readonly Material _rail = new("endpaper");
    private readonly Material _leather = new("hide");
    private readonly Material _ribbon = new("ribbon");
    private readonly Bitmap _icons = Load("navigation");
    internal static readonly Color Indigo = Color.FromArgb(64, 64, 87);
    internal static readonly Color Rule = Color.FromArgb(203, 174, 125);

    /// <summary>从程序资源取得独立的原图，返回的位图由调用方释放。</summary>
    internal static Bitmap Load(string name) => SettingsArtwork.LoadImage($"Parchment.{name}.png");

    /// <summary>同一张整页纸在容器与窗框内沿之间只改变坐标，不随失效区域重新缩放或解码。</summary>
    private sealed class Material : IDisposable
    {
        private readonly Size _size;
        private readonly TextureBrush _brush;
        private Rectangle _bounds;

        /// <summary>保留画刷内的像素，边缘沿原图反射，避免缩放采样到透明黑边。</summary>
        internal Material(string name)
        {
            using var bitmap = Load(name);
            _size = bitmap.Size;
            _brush = new TextureBrush(bitmap, WrapMode.TileFlipXY);
        }

        /// <summary>坐标按本次绘图的原点换算，借出的画刷在同一 UI 线程上立即使用。</summary>
        internal Brush Fit(Rectangle bounds)
        {
            if (bounds == _bounds) return _brush;
            _brush.ResetTransform();
            _brush.TranslateTransform(bounds.Left, bounds.Top);
            _brush.ScaleTransform(Math.Max(1, bounds.Width) / (float)_size.Width, Math.Max(1, bounds.Height) / (float)_size.Height);
            _bounds = bounds;
            return _brush;
        }

        /// <summary>释放原图对应的画刷。</summary>
        public void Dispose() => _brush.Dispose();
    }

    /// <summary>正文和衬纸的原稿按首页的两倍分辨率绘制，背景画刷只在 UI 线程中借用。</summary>
    internal Brush Page(Rectangle bounds) => _page.Fit(bounds);

    /// <summary>侧栏衬纸一直延伸到正文的两个左侧圆角下。</summary>
    internal Brush Rail(Rectangle bounds) => _rail.Fit(bounds);

    /// <summary>标题上的皮纹沿用原来的深棕底色。</summary>
    internal Brush Leather(Rectangle bounds) => _leather.Fit(bounds);

    /// <summary>织纹与金线共用选中项的圆角轮廓。</summary>
    internal Brush Ribbon(Rectangle bounds) => _ribbon.Fit(bounds);

    /// <summary>图集两列分别是浅底、深底用的轮廓。警告和错误继续走原来按状态着色的符号。</summary>
    internal bool PaintIcon(Graphics graphics, HomeIcon icon, bool selected, Rectangle bounds)
    {
        int row = icon switch
        {
            HomeIcon.Pass => 0, HomeIcon.Desktop => 1, HomeIcon.Admin => 2, HomeIcon.User => 3,
            HomeIcon.Add => 4, HomeIcon.Folder => 5, HomeIcon.Log => 6, HomeIcon.Settings => 7,
            _ => -1
        };
        if (row < 0) return false;
        int side = _icons.Width / 2;
        var previous = graphics.InterpolationMode;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(_icons, bounds, selected ? side : 0, row * side, side, side, GraphicsUnit.Pixel);
        graphics.InterpolationMode = previous;
        return true;
    }

    /// <summary>切回默认装扮或关闭首页时归还位图和原生画刷。</summary>
    public void Dispose()
    {
        _page.Dispose();
        _rail.Dispose();
        _leather.Dispose();
        _ribbon.Dispose();
        _icons.Dispose();
    }
}
