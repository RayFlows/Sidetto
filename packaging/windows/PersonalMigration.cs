// 文件职责：更新前记下原安装，换目录成功后只回收已核实的旧程序文件。
// 个人版只在普通权限父进程处理，全机版只处理原全机记录下的受保护目录。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

internal sealed class PersonalMigration
{
    internal const string Record = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}_is1";

    /// <summary>只认本地盘的绝对目录；不访问网络或把相对目录交给管理员进程。</summary>
    internal static string Location(RegistryKey hive, string record)
    {
        using (var key = hive.OpenSubKey(record))
        {
            var path = key == null ? null : key.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\' ||
                new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed) return null;
            path = path.TrimEnd('\\');
            return path.Length > 3 && path.IndexOf(':', 2) < 0 && Path.GetFullPath(path) == path ? path : null;
        }
    }

    /// <summary>只接受更新器传来的原登记目录。首次迁移恢复选址和取消，后续更新沿用全机位置。</summary>
    internal static bool RouteUpdate(ref string[] args, string personal, string machine)
    {
        string[] paths = Array.FindAll(args, a => a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase));
        if (paths.Length != 1) throw new InvalidDataException();
        string source = paths[0].Substring(5).TrimEnd('\\');
        if (machine != null)
        {
            if (!string.Equals(source, machine, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            return false;
        }
        if (personal == null || !string.Equals(source, personal, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        // v0.3.3 和 Beta 1 的更新器已经发布，不能要求它们换参数。保留语言、日志、重启和更新标记，
        // 让内嵌向导按常规流程校验新位置。用户取消时原更新器会收到非零退出码，不会启动新版。
        args = Array.FindAll(args, a => !a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase) &&
            !a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) &&
            !a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase) &&
            !a.Equals("/NOCANCEL", StringComparison.OrdinalIgnoreCase) &&
            !a.Equals("/SUPPRESSMSGBOXES", StringComparison.OrdinalIgnoreCase));
        return true;
    }

    /// <summary>拒绝链接和磁盘根目录。旧卸载记录是个人数据，不能用它定位管理员写入目标。</summary>
    private static bool DirectorySafe(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 4) return false;
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    /// <summary>只替换已登记的原版入口，遇到用户放入的其他程序就保留。过渡版的原入口是 SideStage.exe。</summary>
    private static bool Original(string path, string version)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        var meta = FileVersionInfo.GetVersionInfo(path);
        return (meta.ProductName == "Sidetto" || meta.ProductName == "SideStage") &&
            (meta.ProductVersion ?? "").Split('+')[0] == version &&
            (string.Equals(meta.OriginalFilename, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) ||
             string.Equals(meta.OriginalFilename, Path.GetFileNameWithoutExtension(path) + ".dll", StringComparison.OrdinalIgnoreCase)) &&
            (meta.FileVersion == version.Split('-')[0] + ".0" || meta.FileVersion == version.Split('-')[0]);
    }

    /// <summary>同名入口可能已被新安装接管或被用户修改。只认此次已核实并退役的程序及默认参数。</summary>
    internal static bool MatchesRetiredShortcut(string folder, string[] retired, string prefix, string suffix,
        string target, string arguments, string workingDirectory)
    {
        string expected = Path.Combine(folder, prefix + (suffix == "" ? ".exe" : ".Updater.exe"));
        return Array.Exists(retired, file => string.Equals(file, expected, StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(target, expected, StringComparison.OrdinalIgnoreCase) &&
            arguments == (suffix == "" ? "" : "--repair") &&
            string.Equals((workingDirectory ?? "").TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>全机换目录只处理公共入口，个人迁移只处理当前用户入口。只在开始菜单查找修复工具。</summary>
    private void RetireShortcuts(string[] retired)
    {
        var menu = machine ? Environment.SpecialFolder.CommonPrograms : Environment.SpecialFolder.Programs;
        var desktop = machine ? Environment.SpecialFolder.CommonDesktopDirectory : Environment.SpecialFolder.DesktopDirectory;
        foreach (var area in new[] { menu, desktop })
        foreach (var prefix in new[] { "Sidetto", "SideStage" })
        foreach (var suffix in area == menu ? new[] { "", " 修复工具", " Repair Tool" } : new[] { "" })
        {
            try
            {
                string directory = Environment.GetFolderPath(area);
                if (!DirectorySafe(directory)) continue;
                string path = Path.Combine(directory, prefix + suffix + ".lnk");
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                string before = Digest(path);
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                dynamic shortcut = shell.CreateShortcut(path);
                if (!MatchesRetiredShortcut(folder, retired, prefix, suffix, (string)shortcut.TargetPath,
                    (string)shortcut.Arguments, (string)shortcut.WorkingDirectory)) continue;
                string icon = (string)shortcut.IconLocation;
                if (!string.IsNullOrEmpty(icon) && icon != ",0") continue;
                if (!string.IsNullOrEmpty((string)shortcut.Description) || !string.IsNullOrEmpty((string)shortcut.Hotkey)
                    || (int)shortcut.WindowStyle != 1) continue;
                if (Regular(path) && Digest(path) == before) File.Delete(path);
            }
            catch (Exception) { /* 未能核对时保留入口，不能影响新版本的启动。 */ }
        }
    }

    private string folder, version, uninstaller, registration, parentApproval;
    private bool machine;
    private static readonly string[] Components = { "SideStage.exe", "SideStage.Updater.exe", "SideStage.SessionAgent.exe",
        "Sidetto.Assistant.exe", "Sidetto.Updater.exe", "Sidetto.SessionAgent.exe" };

    /// <summary>在安装器改写登记前记录原目录和卸载入口。只认同一目录的 Inno 卸载器。</summary>
    internal static PersonalMigration Capture(RegistryKey hive, string record, bool allUsers)
    {
        string root = Location(hive, record);
        if (root == null) return null;
        using (var key = hive.OpenSubKey(record))
        {
            if (key == null) return null;
            var command = (key.GetValue("UninstallString", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").Trim('"');
            if (!string.Equals(Path.GetDirectoryName(command), root, StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(Path.GetFileName(command), @"\Aunins[0-9]{3}\.exe\z", RegexOptions.IgnoreCase)) command = null;
            return new PersonalMigration { folder = root, version = key.GetValue("DisplayVersion") as string,
                parentApproval = allUsers ? key.GetValue(DirectoryGuard.ApprovalValue, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string : "",
                uninstaller = command, registration = record, machine = allUsers };
        }
    }

    /// <summary>确认文件和每一层目录都没有指向其他位置。</summary>
    private static bool Regular(string file)
    {
        return DirectorySafe(Path.GetDirectoryName(file)) && File.Exists(file) &&
            (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0;
    }

    /// <summary>用安装包内部的摘要核对落盘内容，也用于区分用户改过的同名资源。</summary>
    private static string Digest(string path)
    {
        using (var input = File.OpenRead(path))
        using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
    }

    /// <summary>只接受安装入口自身的版本和文件清单，防止空目录、旧版本或部分写入触发清理。</summary>
    private static Dictionary<string, string> VerifyTarget(RegistryKey hive, string record, string root)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using (var key = hive.OpenSubKey(record))
            if (key == null || key.GetValue("DisplayVersion") as string != assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion)
                return null;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var stream = assembly.GetManifestResourceStream("Sidetto.InstalledFiles"))
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(stream))
            {
                string row;
                while ((row = reader.ReadLine()) != null)
                {
                    var fields = row.Split('|');
                    if (fields.Length != 2) return null;
                    string path = Path.Combine(root, fields[0]);
                    if (!Regular(path) || Digest(path) != fields[1]) return null;
                    files.Add(fields[0], fields[1]);
                }
            }
        }
        return files.ContainsKey("Sidetto.exe") && files.ContainsKey("Sidetto.Updater.exe") ? files : null;
    }

    /// <summary>将卸载登记、版本资源和 Inno 日志头中的应用标识配对。不会执行旧卸载器的启动项恢复操作。</summary>
    private bool UninstallerMatches()
    {
        if (uninstaller == null || !Regular(uninstaller)) return false;
        string log = Path.ChangeExtension(uninstaller, "dat");
        if (!Regular(log)) return false;
        var info = FileVersionInfo.GetVersionInfo(uninstaller);
        string name = (info.ProductName ?? "").Trim();
        if ((name != "Sidetto" && name != "SideStage") || (info.ProductVersion ?? "").Trim() != version) return false;
        using (var input = new BinaryReader(File.OpenRead(log)))
        {
            var header = input.ReadBytes(128);
            return header.Length == 128 && Encoding.ASCII.GetString(header, 0, 64).StartsWith("Inno Setup Uninstall Log ", StringComparison.Ordinal) &&
                Encoding.ASCII.GetString(header, 64, 64).TrimEnd('\0').Equals("{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>个人登记需要一直指向原版本。全机安装会覆盖原登记，所以改为复核旧目录的权限。</summary>
    private bool StillOriginal()
    {
        if (!DirectorySafe(folder) || string.IsNullOrEmpty(version)) return false;
        if (machine) return DirectoryGuard.CheckInstalled(folder, parentApproval) == 0;
        var now = Capture(Registry.CurrentUser, registration, false);
        return now != null && now.folder == folder && now.version == version && now.uninstaller == uninstaller;
    }

    /// <summary>在改动前检查整组已确认的程序文件，任一仍在使用时暂停本次清理。</summary>
    private static void CheckAvailable(IEnumerable<string> files)
    {
        foreach (var path in files)
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    /// <summary>首次换目录前在普通账户下检查旧入口。安装向导不能以管理员权限探测个人登记中的文件。</summary>
    internal bool ReadyForMove()
    {
        if (machine || !StillOriginal() || !UninstallerMatches()) return false;
        string app = Path.Combine(folder, "Sidetto.exe");
        if (File.Exists(app) ? !Original(app, version) : !Original(Path.Combine(folder, "SideStage.exe"), version)) return false;
        var files = new List<string> { uninstaller, Path.ChangeExtension(uninstaller, "dat") };
        if (File.Exists(app)) files.Add(app);
        foreach (var component in Components)
        {
            string path = Path.Combine(folder, component);
            if (Original(path, version)) files.Add(path);
        }
        CheckAvailable(files);
        return true;
    }

    /// <summary>仅删除空目录。用户创建的文件和链接保留在原位置。</summary>
    private static void RemoveEmpty(string path)
    {
        if (!DirectorySafe(path) || Directory.GetFileSystemEntries(path).Length != 0) return;
        try { Directory.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>换目录后核验新版及原版归属；无法确认或文件被占用时通知调用方，不能把失败当作清理成功。</summary>
    internal bool Complete(RegistryKey machineHive, bool legacyRestart)
    {
        string root = Location(machineHive, registration);
        if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)) return machine;
        if (!DirectorySafe(root) || !StillOriginal()) return false;
        if ((root + "\\").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ||
            (folder + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var files = VerifyTarget(machineHive, registration, root);
        if (files == null || !UninstallerMatches()) return false;
        string old = Path.Combine(folder, "Sidetto.exe");
        string previous = Path.Combine(folder, "SideStage.exe");
        bool sidetto = Original(old, version);
        if (!sidetto && (File.Exists(old) || !Original(previous, version))) return false;
        var retire = new List<string>();
        foreach (string name in Components)
        {
            string file = Path.Combine(folder, name);
            if (Original(file, version)) retire.Add(file);
        }
        foreach (var pair in files)
        {
            if (pair.Key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            string path = Path.Combine(folder, pair.Key);
            if (Regular(path) && Digest(path) == pair.Value) retire.Add(path);
        }
        string license = Path.Combine(folder, @"Licenses\SideStage-LICENSE.txt");
        if (Regular(license) && Digest(license) == files[@"Licenses\Sidetto-LICENSE.txt"]) retire.Add(license);
        retire.Add(Path.ChangeExtension(uninstaller, "dat"));
        retire.Add(uninstaller);
        CheckAvailable(retire);
        if (sidetto) CheckAvailable(new[] { old });
        if (!StillOriginal() || Location(machineHive, registration) != root) return false;
        if (legacyRestart)
        {
            string stage = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            using (var link = Assembly.GetExecutingAssembly().GetManifestResourceStream("Sidetto.MigrationLink"))
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) link.CopyTo(output);
            try
            {
                if (sidetto) File.Replace(stage, old, null); else File.Move(stage, old);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        foreach (string file in retire) if (Regular(file)) File.Delete(file); else return false;
        if (sidetto && !legacyRestart) File.Delete(old);
        if (registration == Record)
        {
            // 主程序可能已替换为旧更新器的一次性转交入口。其旧菜单和桌面图标仍应指向新安装。
            if (sidetto) retire.Add(old);
            RetireShortcuts(retire.ToArray());
        }
        if (!machine)
        {
            if (!StillOriginal()) return false;
            Registry.CurrentUser.DeleteSubKey(registration, false);
        }
        foreach (string part in new[] { @"Artwork\Fonts", "Artwork", "Licenses", "" }) RemoveEmpty(Path.Combine(folder, part));
        return true;
    }
}
