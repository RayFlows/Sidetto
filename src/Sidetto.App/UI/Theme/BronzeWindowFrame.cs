/*
 * 文件名称：BronzeWindowFrame.cs
 * 文件职责：根据参考图的边缘取样，绘制棕黑外线、受光铜面与内侧暗底。
 * 几何约定：窗口裁切和铜边共用同一条外轮廓。所有宽度以 96 DPI 下的逻辑像素表示。
 * 绘制边界：四条边和转角属于同一个闭合图形，窗口拉伸只改变直边长度。
 */

using System.Drawing.Drawing2D;

namespace Sidetto.App;

/// <summary>提供古铜外框的轮廓和颜色，供验收窗体绘制与裁切使用。</summary>
internal static class BronzeWindowFrame
{
    internal const int CornerRadius = 27;
    internal const int RimWidth = 8;
    internal static readonly Color OuterInk = Color.FromArgb(85, 69, 54);
    private static readonly Color Bronze = Color.FromArgb(145, 125, 100);
    private static readonly Color Highlight = Color.FromArgb(161, 139, 112);
    private static readonly Color BevelShade = Color.FromArgb(106, 85, 64);
    internal static readonly Color Recess = Color.FromArgb(83, 66, 48);

    /// <summary>按内沿的实际位置计算矩形留边，保证远程画面或设置面板的四角都落在圆弧内。</summary>
    internal static int ContentInset(float scale, bool maximized, int inset = RimWidth)
    {
        // 在 45 度方向，圆弧到其外接正方形角点的单轴距离为 r × (1 − 1/√2)。
        double clearance = maximized ? 0 : (CornerRadius - inset) * (1 - 1 / Math.Sqrt(2));
        return (int)Math.Ceiling((inset + clearance) * scale);
    }

    /// <summary>建立一条闭合的像素坐标路径；最大化时半径为零，沿显示器工作区直角收口。</summary>
    internal static GraphicsPath Outline(RectangleF bounds, float radius)
    {
        GraphicsPath path = new();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// 原生子窗口只能整像素裁切。只保留完全落在纸面内的像素，
    /// 穿过内圆弧的像素由同一条内沿路径在铜面上直接抗锯齿绘制。
    /// </summary>
    internal static Region CreateInnerContentRegion(Size frameSize, float scale, int contentTop)
    {
        int side = (int)Math.Ceiling(RimWidth * scale);
        int height = frameSize.Height - contentTop;
        var region = new Region(Rectangle.FromLTRB(side, 0, frameSize.Width - side, height - side));
        double center = CornerRadius * scale;
        double radius = (CornerRadius - RimWidth) * scale;
        for (int inset = side; inset < center; inset++)
        {
            // 以这一行像素的下沿求交点，左右对称地向内取整。
            double dy = center - inset;
            int cut = (int)Math.Ceiling(center - Math.Sqrt(Math.Max(0, radius * radius - dy * dy)));
            int y = height - 1 - inset;
            region.Exclude(new Rectangle(0, y, cut, 1));
            region.Exclude(new Rectangle(frameSize.Width - cut, y, cut, 1));
        }
        return region;
    }

    /// <summary>绘制铜条与内侧暗底。主页由页面容器自己铺到内沿；其他特殊窗体可显式提供纸面底色。</summary>
    internal static void Paint(Graphics graphics, Size size, float scale, bool maximized,
        Rectangle workspace, int fillBottom, Color fillColor, int inset = RimWidth, Color? paperBelow = null,
        Action<Graphics, GraphicsPath>? homePaper = null, ParchmentArtwork? artwork = null)
    {
        if (Math.Min(size.Width, size.Height) <= 2 * RimWidth * scale) return;
        GraphicsState state = graphics.Save();
        try
        {
            // 中央矩形另有原生子窗口，拖边重绘时只需给实际露出的边框着色。
            if (!workspace.IsEmpty) graphics.ExcludeClip(workspace);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            float radius = maximized ? 0 : CornerRadius;
            Color shade = artwork == null ? BevelShade : Color.FromArgb(115, 83, 56);
            Color light = artwork == null ? Highlight : Color.FromArgb(224, 198, 150);
            FillBand(shade, 2, 2, 2);
            FillBand(light, 2, 2, 3.5f);
            FillBand(artwork == null ? Bronze : Color.FromArgb(181, 148, 102), 2, 3.5f, 4);
            FillBand(shade, 7, 6, 6);
            FillBand(light, 7.5f, 8, 6);
            if (homePaper != null)
            {
                // 主页的内沿直接使用容器原来的两种纸面。先画暗底再叠纸会在弧线上混出黑边。
                var split = graphics.Save();
                graphics.SetClip(new Rectangle(0, fillBottom, size.Width, size.Height - fillBottom), CombineMode.Intersect);
                using GraphicsPath inner = Band(RimWidth, RimWidth, RimWidth);
                homePaper(graphics, inner);
                graphics.Restore(split);
                graphics.SetClip(new Rectangle(0, 0, size.Width, fillBottom), CombineMode.Intersect);
            }
            FillBand(Recess, RimWidth, RimWidth, RimWidth);
            if (paperBelow is Color paper && fillBottom < size.Height)
            {
                var split = graphics.Save();
                graphics.SetClip(new Rectangle(0, fillBottom, size.Width, size.Height - fillBottom), CombineMode.Intersect);
                FillBand(paper, inset, inset, inset);
                graphics.Restore(split);
            }
            if (fillBottom <= 0) return;
            if (fillBottom < size.Height)
                graphics.SetClip(new Rectangle(0, 0, size.Width, fillBottom), CombineMode.Intersect);
            if (artwork == null) FillBand(fillColor, inset, inset, inset);
            else
            {
                using var caption = Band(inset, inset, inset);
                int edge = (int)Math.Round(inset * scale);
                graphics.FillPath(artwork.Leather(Rectangle.FromLTRB(edge, edge, size.Width - edge, fillBottom)), caption);
            }

            // 横向内缩固定铜条厚度；上、下内缩的差值决定铜面哪一侧露出窄高光。
            GraphicsPath Band(float side, float top, float bottom)
            {
                RectangleF bounds = RectangleF.FromLTRB(side * scale, top * scale,
                    size.Width - side * scale, size.Height - bottom * scale);
                return Outline(bounds, Math.Max(0, radius - side) * scale);
            }

            void FillBand(Color color, float side, float top, float bottom)
            {
                using GraphicsPath path = Band(side, top, bottom);
                using SolidBrush brush = new(color);
                graphics.FillPath(brush, path);
            }
        }
        finally { graphics.Restore(state); }
    }
}
