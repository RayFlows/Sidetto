/*
 * 文件职责：为远程设置和子会话助手绘制应用图标。第三方图标随程序内置，未安装时也能识别。
 * Windows 远程桌面沿用系统图标。图标和页面一起释放，跨屏时按当前 DPI 绘制。
 */
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security;

namespace Sidetto.App;

/// <summary>与标题共用一行的装饰图标。应用名称由相邻的文字控件提供。</summary>
internal sealed class RemoteAppIcon : Control
{
    private readonly Bitmap? _image;

    /// <summary>从 Windows 系统目录读取远程桌面连接图标，精简系统可使用显示器符号。</summary>
    internal static RemoteAppIcon WindowsDesktop(Font font)
    {
        Bitmap? image = null;
        try
        {
            using var original = Icon.ExtractIcon(Path.Combine(Environment.SystemDirectory, "mstsc.exe"), 0, 48);
            image = original?.ToBitmap();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
            or SecurityException or ExternalException or OutOfMemoryException)
        {
            // 系统组件缺失时保留远程桌面设置。
        }
        return new RemoteAppIcon(image) { Font = font };
    }

    /// <summary>读取内置的 UU 远程图标。</summary>
    internal static RemoteAppIcon Uu() => new(SettingsArtwork.LoadImage("RemoteApps.Uu.png"));

    /// <summary>读取内置的 ToDesk 图标。</summary>
    internal static RemoteAppIcon ToDesk() => new(SettingsArtwork.LoadImage("RemoteApps.ToDesk.png"));

    /// <summary>读取内置的向日葵图标。</summary>
    internal static RemoteAppIcon Sunlogin() => new(SettingsArtwork.LoadImage("RemoteApps.Sunlogin.png"));

    /// <summary>让图标跟随页面缩放，切换显示器时仍从原图采样。</summary>
    private RemoteAppIcon(Bitmap? image)
    {
        _image = image;
        TabStop = false;
        Anchor = AnchorStyles.Left;
        AccessibleRole = AccessibleRole.None;
        DrawerMetrics.Bind(this, () => Size = LogicalToDeviceUnits(new Size(20, 20)));
        DrawerMetrics.Margin(this, PaperFieldSurface.TextInset, 0, 7, 0);
    }

    /// <summary>以相同的尺寸居中绘制本机图标或纸面配色的后备符号。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        if (_image == null)
        {
            TextRenderer.DrawText(e.Graphics, "\uE7F4", Font, ClientRectangle, PaperFieldSurface.Brass,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        if (Enabled)
        {
            e.Graphics.DrawImage(_image, ClientRectangle);
            return;
        }
        using var gray = new ImageAttributes();
        gray.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = .30f, Matrix01 = .30f, Matrix02 = .30f,
            Matrix10 = .59f, Matrix11 = .59f, Matrix12 = .59f,
            Matrix20 = .11f, Matrix21 = .11f, Matrix22 = .11f,
            Matrix33 = .75f
        });
        e.Graphics.DrawImage(_image, ClientRectangle, 0, 0, _image.Width, _image.Height, GraphicsUnit.Pixel, gray);
    }

    /// <summary>返回总览时释放当前分组持有的图像。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        base.Dispose(disposing);
    }
}
