// 文件职责：兼容只会重新打开旧目录 Sidetto.exe 的历史更新器，仅读取全机登记并转交固定入口。
using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Reflection;
[assembly: AssemblyTitle("Sidetto Migration Link")]
[assembly: AssemblyProduct("Sidetto")]
internal static class MigrationLink
{
    /// <summary>不转发外部参数，不接受个人注册表提供的目标。全机版已卸载时停止。</summary>
    private static int Main()
    {
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}_is1"))
            {
                if (key == null) return 1;
                var root = key.GetValue("InstallLocation") as string;
                if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root)) return 1;
                var target = Path.GetFullPath(Path.Combine(root, "Sidetto.exe"));
                if (string.Equals(target, Assembly.GetExecutingAssembly().Location, StringComparison.OrdinalIgnoreCase)) return 1;
                using (var child = Process.Start(new ProcessStartInfo(target) { WorkingDirectory = root, UseShellExecute = false }))
                    return child == null ? 1 : 0;
            }
        }
        catch (Exception) { return 1; }
    }
}
