// 文件职责：在登记所属账户读取本地图标。跨账户只传定长像素，主桌面不打开对方指定的文件或解析图片格式。
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sidetto.StartupGate;

namespace Sidetto.App;

internal static class StartupIcon
{
    internal const int Side = 48;
    internal const int Bytes = Side * Side * 4;

    /// <summary>主桌面、助手和个人启动项工具共用相同的图标来源。无法提取时只保留占位图。</summary>
    internal static Bitmap? Read(string path)
    {
        try
        {
            if (!Dispatcher.LocalPath(path) || !File.Exists(path)) return null;
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                using var original = Image.FromFile(path);
                return new Bitmap(original, Side, Side);
            }
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                using var original = Icon.ExtractIcon(path, 0, Side);
                return original?.ToBitmap();
            }
        }
        catch (Exception error) when (Unavailable(error)) { }
        return null;
    }

    /// <summary>统一尺寸和透明通道，取不到图标时只回空数组。一次传一张，不随清单长度增加帧大小。</summary>
    internal static byte[] Pixels(Bitmap? image)
    {
        if (image == null) return [];
        try
        {
            using var scaled = new Bitmap(image, Side, Side);
            var bytes = new byte[Bytes];
            var data = scaled.LockBits(new(0, 0, Side, Side), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(data.Scan0, bytes, 0, Bytes); }
            finally { scaled.UnlockBits(data); }
            return bytes;
        }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    /// <summary>只接受完整的一张固定尺寸位图。尺寸、步长以及复制长度都不由对端指定。</summary>
    internal static Bitmap? FromPixels(byte[]? bytes)
    {
        if (bytes is not { Length: Bytes }) return null;
        var result = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        try
        {
            var data = result.LockBits(new(0, 0, Side, Side), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(bytes, 0, data.Scan0, Bytes); }
            finally { result.UnlockBits(data); }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>无法访问或损坏的图标不影响启动项清单及开关。</summary>
    internal static bool Unavailable(Exception error) => error is IOException or ArgumentException or UnauthorizedAccessException
        or ExternalException or OutOfMemoryException or System.Security.SecurityException or NotSupportedException;
}
