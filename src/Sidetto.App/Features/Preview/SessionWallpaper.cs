// 文件职责：从 Windows 主题缓存读取已核验用户的壁纸，不捕获桌面，也不跟随用户指定的网络文件。
using Microsoft.Win32;
using System.Security;
using System.Security.Principal;

namespace Sidetto.App;

internal static class SessionWallpaper
{
    /// <summary>重开应用只恢复曾核验连接过的账户。仅记录 SID 标记，不把他人的壁纸拷进本机配置。</summary>
    internal static bool CanRestore(string settingsKey, string sid)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
            return key?.GetValue("SessionWallpaper." + sid) is 1;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException) { return false; }
    }

    /// <summary>按 Windows 身份保存连接标记，删除账户时同步移除。保存失败仍可用本次的内存缓存。</summary>
    internal static bool Remember(string settingsKey, string sid, bool connected)
    {
        return AccountPreviewPreferences.TryChange(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(settingsKey);
            string name = "SessionWallpaper." + sid;
            if (connected) key.SetValue(name, 1);
            else key.DeleteValue(name, false);
        });
    }

    /// <summary>未连接或主题缓存不可读时统一显示 Windows 默认背景。</summary>
    internal static Bitmap? ReadDefault() => ReadImage(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper", "Windows", "img0.jpg"));

    /// <summary>只使用系统登记的本地配置目录和固定文件名；不跟随目录联接或文件链接。</summary>
    internal static Bitmap? ReadProfile(string sid)
    {
        try
        {
            if (new SecurityIdentifier(sid).Value != sid) return null;
            using var profile = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
            if (profile?.GetValue("ProfileImagePath") is not string folder ||
                !Path.IsPathFullyQualified(folder) || Path.GetPathRoot(folder) is not { Length: 3 } root ||
                root[1] != ':' || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
            var path = Path.Combine(folder, @"AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper");
            for (FileSystemInfo? item = new FileInfo(path); item != null;
                 item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
                if (!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return ReadImage(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or ArgumentException
            or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    /// <summary>限制解码尺寸和内存，缩成卡片所需的位图后立即释放源文件。</summary>
    private static Bitmap? ReadImage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is 0 or > 32 * 1024 * 1024) return null;
            using var source = Image.FromStream(stream, false, false);
            if ((long)source.Width * source.Height > 64_000_000) return null;
            double scale = Math.Min(1, 1520d / Math.Max(source.Width, source.Height));
            return new Bitmap(source, Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or ArgumentException
            or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { return null; }
    }
}
