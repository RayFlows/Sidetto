/*
 * 文件职责：按 Windows 的安装记录和服务目录检查远控客户端，供主窗口显示安装状态。
 * 检查范围：只读本机登记的路径。连接时仍由各自的远控模块核对进程和签名。
 */
using System.Security;
using Microsoft.Win32;
using Sidetto.StartupGate;

namespace Sidetto.App;

internal readonly record struct RemoteAppInstallations(bool Uu, bool ToDesk, bool Sunlogin)
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string Services = @"SYSTEM\CurrentControlSet\Services\";

    /// <summary>启动和进入远程设置页时各检查一次。向日葵的新旧版本使用过两组名称。</summary>
    internal static RemoteAppInstallations Read() => new(
        Installed("GameViewer", "GameViewer.exe", "GameViewerService"),
        Installed("ToDesk", "ToDesk.exe", "ToDesk_Service"),
        Installed("Oray AweSun RemoteClient", "AweSun.exe", "AweSunService") ||
        Installed("Oray Sunlogin RemoteClient", "SunloginClient.exe", "SunloginService"));

    /// <summary>兼顾当前用户和全机安装。服务停止时仍可从服务所在目录找到客户端。</summary>
    private static bool Installed(string product, string executable, string service) =>
        Registered(RegistryHive.CurrentUser, RegistryView.Default, Uninstall + product, executable) ||
        Registered(RegistryHive.LocalMachine, RegistryView.Registry64, Uninstall + product, executable) ||
        Registered(RegistryHive.LocalMachine, RegistryView.Registry32, Uninstall + product, executable) ||
        Registered(RegistryHive.LocalMachine, RegistryView.Registry64, Services + service, executable, service: true);

    /// <summary>某一项缺失或受限时继续检查下一个来源。</summary>
    private static bool Registered(RegistryHive hive, RegistryView view, string path, string executable, bool service = false)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(path);
            if (key == null) return false;
            if (service) return HasClient(executable, key.GetValue("ImagePath") as string);
            return HasClient(executable, key.GetValue("InstallLocation") as string, directory: true) ||
                HasClient(executable, key.GetValue("DisplayIcon") as string) ||
                HasClient(executable, key.GetValue("UninstallString") as string);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>图标路径可能带序号，服务和卸载命令可能带参数。只在对应目录核对客户端文件。</summary>
    internal static bool HasClient(string executable, string? value, bool directory = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string path = value.Trim();
        if (directory) path = path.Trim('"');
        else
        {
            // DisplayIcon 常写成 "程序路径",0。部分安装器也会直接写入带空格的完整路径。
            int comma = path.LastIndexOf(',');
            if (comma >= 0 && int.TryParse(path.AsSpan(comma + 1), out _)) path = path[..comma].TrimEnd();
            if (!Dispatcher.TrySplit(path, out string program, out _))
            {
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
                program = path;
            }
            path = Path.GetDirectoryName(program) ?? "";
        }
        string client = Path.Combine(path, executable);
        return Dispatcher.LocalPath(client) && (File.Exists(client) ||
            (executable == "GameViewer.exe" && File.Exists(Path.Combine(path, "bin", executable))));
    }
}
