// 文件职责：共享工作区的 Windows 平台契约与系统查询实现，不包含业务流程。
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Sidetto.Windows.Platform.Workspace;

/// <summary>工作区所需的文件系统与身份查询，可替换为测试替身。</summary>
internal interface IWorkspacePlatform
{
    string GetPublicFolder();
    bool DirectoryExists(string path);
    bool IsReparsePoint(string path);
    bool IsAdministrator { get; }
    string GetCurrentUserSid();
    string GetVolumeIdentity(string path);
    long GetAvailableFreeSpace(string path);
    bool IsDriveReady(string path);
}

internal sealed class WindowsWorkspacePlatform : IWorkspacePlatform
{
    private static readonly Guid PublicFolderId = new("DFDF76A2-C82A-4D63-906A-5644AC457385");

    public string GetPublicFolder()
    {
        try
        {
            Guid id = PublicFolderId;
            int result = SHGetKnownFolderPath(ref id, 0, 0, out nint pointer);
            if (result == 0 && pointer != 0)
            {
                try { return Path.GetFullPath(Marshal.PtrToStringUni(pointer)!); }
                finally { Marshal.FreeCoTaskMem(pointer); }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            // 使用下方兼容兜底。
        }
        string env = Environment.GetEnvironmentVariable("PUBLIC") ?? "";
        return Directory.Exists(env) ? env : @"C:\Users\Public";
    }

    public bool DirectoryExists(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public bool IsReparsePoint(string path)
    {
        try
        {
            if (!Directory.Exists(path) && !File.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public string GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("无法确定当前 Windows 用户 SID。");
    }

    public string GetVolumeIdentity(string path)
    {
        string existing = NearestExisting(path);
        try
        {
            var builder = new StringBuilder(1024);
            if (GetVolumePathNameW(existing, builder, builder.Capacity))
            {
                string mount = builder.ToString();
                if (GetVolumeInformationW(mount, null, 0, out uint serial, out _, out _, null, 0))
                    return $"{mount}|{serial:X8}";
                return mount;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 回退到盘符。
        }
        return Path.GetPathRoot(existing) ?? existing;
    }

    public long GetAvailableFreeSpace(string path)
    {
        string existing = NearestExisting(path);
        try
        {
            if (GetDiskFreeSpaceExW(existing, out ulong available, out _, out _))
                return available > long.MaxValue ? long.MaxValue : (long)available;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 回退到 DriveInfo。
        }
        try
        {
            string? root = Path.GetPathRoot(existing);
            return string.IsNullOrEmpty(root) ? 0 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return 0; }
    }

    public bool IsDriveReady(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(NearestExisting(path));
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).IsReady;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    internal static string NearestExisting(string path)
    {
        string current = Path.GetFullPath(path);
        while (!Directory.Exists(current) && !File.Exists(current))
        {
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent == current) return Path.GetPathRoot(current) ?? current;
            current = parent;
        }
        return current;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volume, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, StringBuilder? volumeName, int volumeNameSize,
        out uint serial, out uint maxComponent, out uint flags, StringBuilder? fileSystem, int fileSystemSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceExW(string directory, out ulong available, out ulong total, out ulong free);
}
