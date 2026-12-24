/*
 * 文件职责：安装成功或切换语言后，在当前用户的 Windows 桌面重新打开主程序。
 * 权限约定：个人安装器的受限权限只用于安装。新窗口从桌面正常启动，自行读取启动偏好并请求授权。
 * 账户边界：只向同一账户的普通桌面提交已核实的主程序路径。没有合适的桌面时，提示从开始菜单打开。
 */
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sidetto.App;

/// <summary>交接前后核对的是同一份安装。只有从个人安装迁往全机时，更新器才能改从新位置启动。</summary>
internal sealed record UpdateInstallation(string Directory, string Version, bool Machine)
{
    /// <summary>按全机优先顺序读取实际登记。在原窗口退出前就检查共享目录权限和目录链接。</summary>
    internal static UpdateInstallation Read(string registration)
    {
        using var machine = Registry.LocalMachine.OpenSubKey(registration);
        using var personal = machine == null ? Registry.CurrentUser.OpenSubKey(registration) : null;
        var entry = machine ?? personal;
        if (entry?.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path ||
            entry.GetValue("DisplayVersion") is not string { Length: > 0 } version ||
            path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
            !Path.IsPathFullyQualified(path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidOperationException(UiText.UpdateLocation);
        path = Path.TrimEndingDirectorySeparator(path);
        if (Path.GetFullPath(path) != path || path.Length < 4)
            throw new InvalidOperationException(UiText.UpdateLocation);
        for (var part = new DirectoryInfo(path); part != null; part = part.Parent)
            if (!part.Exists || part.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(UiText.UpdateLocation);
        if (machine != null)
        {
            string approval = machine.GetValue(DirectoryGuard.ApprovalValue, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            int check = DirectoryGuard.CheckInstalled(path, approval);
            if (check != 0) throw new IOException(check switch
            {
                DirectoryGuard.EditableParent or DirectoryGuard.ReplaceableParent => UiText.UpdateReplaceableParent,
                DirectoryGuard.CannotOpen => UiText.UpdatePathUnavailable,
                _ => UiText.UpdateFolderChanged
            });
        }
        return new(path, version, machine != null);
    }

    /// <summary>安装器退出后复核版本、安装范围和入口。不能从旧目录或其他版本重新打开。</summary>
    internal string RestartDirectory(UpdateInstallation result, string version, string executable)
    {
        if (result.Version != version || (Machine && !result.Machine) ||
            (Machine == result.Machine && !DesktopRestart.IsInstalledDirectory(Directory, result.Directory)))
            throw new IOException(UiText.InstallationRecordError);
        string path = Path.Combine(result.Directory, executable);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(UiText.InstallationRecordError);
        return result.Directory;
    }
}

internal static class DesktopRestart
{
    internal const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    internal const string UninstallKey = UninstallRoot + "{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}_is1";
    // 重启信号归发起更新的用户；全机卸载记录不能用作会被其他账户抢走的一次性信号。
    internal const string RestartKey = @"Software\Sidetto\SetupRestart";

    /// <summary>全机安装优先。只有尚未迁移的个人版才读取个人卸载记录。</summary>
    internal static RegistryKey? OpenInstallation(string registration) =>
        Registry.LocalMachine.OpenSubKey(registration) ?? Registry.CurrentUser.OpenSubKey(registration);

    private const string PendingValue = "SidettoPendingDesktopRestart";
    private const string LegacyPendingValue = "SideStagePendingDesktopRestart";

    /// <summary>重启当前副本，不沿用首次授权的临时参数。用户关闭启动授权时交回普通桌面启动。</summary>
    internal static void Reopen(bool standard)
    {
        string app = Environment.ProcessPath ?? throw new IOException(UiText.LaunchRejected);
        // 直接执行 dotnet Sidetto.dll 时进程是 dotnet.exe，重启仍使用同目录的应用入口。
        if (Path.GetFileName(app).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            app = Path.Combine(AppContext.BaseDirectory, StartupElevation.ExecutableName);
        if (StartupElevation.IsAdministrator() && !StartupElevation.IsEnabled(StartupElevation.SettingsKey))
        {
            using var identity = WindowsIdentity.GetCurrent();
            Open(app, identity);
            return;
        }
        var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        if (standard) start.ArgumentList.Add("--standard");
        using var process = Process.Start(start) ?? throw new IOException(UiText.LaunchRejected);
    }

    /// <summary>独立修复工具也要从当前用户登记的目录启动，主程序文件此时可能已经缺失。</summary>
    internal static bool IsInstalledDirectory(string? location, string? directory) =>
        !string.IsNullOrWhiteSpace(location) && Path.IsPathFullyQualified(location) && !string.IsNullOrWhiteSpace(directory) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(location)),
            Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase);

    /// <summary>只接受登记目录内的两代主程序。交接更新与安装后重启使用同一判断。</summary>
    internal static bool IsInstalledApp(string? location, string? app) =>
        IsInstalledDirectory(location, Path.GetDirectoryName(app)) &&
        (string.Equals(Path.GetFileName(app), "SideStage.exe", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Path.GetFileName(app), "Sidetto.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 只在本次成功安装登记的目录领取一次桌面重启请求。先消费再打开，避免桌面启动的第二个进程循环重启。
    /// 旧版更新器同样会无参数启动新版，因而这条路径从首次升级便生效。
    /// </summary>
    internal static bool TryOpenPending(string registration, string app, WindowsIdentity caller)
    {
        if (registration == UninstallKey)
        {
            using var machine = Registry.LocalMachine.OpenSubKey(registration);
            if (machine != null)
            {
                if (!IsInstalledApp(machine.GetValue("InstallLocation") as string, app)) return false;
                registration = RestartKey;
            }
        }
        if (!TryTakePending(registration, app)) return false;
        Open(app, caller);
        return true;
    }

    /// <summary>两代安装器的请求同时存在时，先清理旧标记，再由成功领取新版标记的窗口重启。</summary>
    internal static bool TryTakePending(string registration, string app)
    {
        bool current, legacy;
        using (var read = Registry.CurrentUser.OpenSubKey(registration))
        {
            if (read?.GetValue("InstallLocation") is not string location || !IsInstalledApp(location, app))
                return false;
            current = read.GetValue(PendingValue) is 1;
            legacy = read.GetValue(LegacyPendingValue) is 1;
            if (!current && !legacy) return false;
        }
        using var key = Registry.CurrentUser.OpenSubKey(registration, writable: true)
            ?? throw new IOException(UiText.InstallationRecordError);
        if (current && legacy) key.DeleteValue(LegacyPendingValue, throwOnMissingValue: false);
        try { key.DeleteValue(current ? PendingValue : LegacyPendingValue, throwOnMissingValue: true); }
        catch (ArgumentException) { return false; } // 同时打开的另一个窗口已经领取了请求。
        return true;
    }

    /// <summary>核对当前桌面的账户和权限，再把安装目录中的主程序作为单个路径参数交给系统资源管理器。</summary>
    private static void Open(string app, WindowsIdentity caller)
    {
        nint desktop = GetShellWindow();
        if (desktop == 0 || GetWindowThreadProcessId(desktop, out uint processId) == 0)
            throw new IOException(UiText.ExplorerMissing);
        const uint queryLimitedInformation = 0x1000, queryToken = 0x0008;
        using var process = OpenProcess(queryLimitedInformation, false, processId);
        if (process.IsInvalid || !OpenProcessToken(process, queryToken, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        {
            // TokenElevation 只需查询权限，不需要复制资源管理器的令牌。
            const int tokenElevation = 20;
            if (!GetTokenInformation(token, tokenElevation, out int elevated, sizeof(int), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (caller.User is null || owner.User != caller.User || elevated != 0)
                throw new IOException(UiText.DesktopLaunchError);
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var open = new ProcessStartInfo(Path.Combine(windows, "explorer.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(app)!
        };
        open.ArgumentList.Add(app);
        using var request = Process.Start(open) ?? throw new IOException(UiText.LaunchRejected);
    }

    /// <summary>查找本次交互桌面的 Shell 窗口，不枚举其他登录会话。</summary>
    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    /// <summary>取得桌面窗口的进程号，供读取其账户身份。</summary>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    /// <summary>仅以查询权限打开桌面进程。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);

    /// <summary>只读取桌面令牌，不复制令牌或用它创建进程。</summary>
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    /// <summary>读取桌面令牌的实际提升状态，用于执行前核对启动环境。</summary>
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int elevation, int size, out int length);
}
