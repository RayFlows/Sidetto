// 文件职责：以小窗预览首页的纸张与侧栏配色，不提前加载整套装扮素材。
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal sealed class HomeThemeOption : AppearanceOption
{
    private Bitmap? _sample;
    internal HomeTheme Theme { get; }

    /// <summary>为整格可点的装扮选项设置本地化名称。</summary>
    internal HomeThemeOption(HomeTheme theme, Font text, bool selected) : base(text, selected)
    {
        Theme = theme;
        Text = theme == HomeTheme.Parchment ? UiText.HomeThemeParchment : UiText.HomeThemeDefault;
    }

    /// <summary>首次显示时读取小图；窄窗口下等比缩小，为选中标记留出两侧空白。</summary>
    protected override void PaintSample(Graphics graphics, Rectangle area)
    {
        _sample ??= ParchmentArtwork.Load(Theme == HomeTheme.Parchment ? "sample-parchment" : "sample-default");
        int width = Math.Min(LogicalToDeviceUnits(54), area.Width - LogicalToDeviceUnits(40));
        if (width <= 0) return;
        int height = width * _sample.Height / _sample.Width;
        var state = graphics.Save();
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(_sample, (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
        graphics.Restore(state);
    }

    /// <summary>随通用设置页释放预览小图。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _sample?.Dispose();
        base.Dispose(disposing);
    }
}
