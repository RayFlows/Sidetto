/*
 * 文件职责：让独立登录代理在 Sidetto 卸载后仍能还原当前账户的个人启动登记。
 * 恢复范围：只处理指向自身目录、带完整 GUID 的 Run、启动快捷方式和个人登录任务，不执行原命令或修改其他账户。
 * 构建约定：同时编入主程序和仅依赖 .NET Framework 的代理，以隔离登记测试同一份恢复代码。
 */
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Sidetto.StartupGate
{
    internal static class PersonalRestore
    {
        /// <summary>锁定自己的备份目录，逐项恢复个人登记。一个条目失败时继续其余条目，保留失败项供重试。</summary>
        internal static List<string> Restore(string directory, string versionKey, string startupFolder)
        {
            var failures = new List<string>();
            directory = Path.GetFullPath(directory).TrimEnd('\\');
            using (var hash = SHA256.Create())
            using (var mutex = new Mutex(false, @"Global\SideStage.StartupRules." +
                BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(directory))).Replace("-", "")))
            {
                bool locked = false;
                try
                {
                    try { locked = mutex.WaitOne(1500); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) throw new IOException(Text("其他窗口正在修改启动项，请稍后重试。", "Another window is changing startup apps. Try again shortly."));
                    RestoreLocked(directory, versionKey, startupFolder, failures);
                }
                catch (Exception error) when (Recoverable(error)) { failures.Add(error.Message); }
                finally { if (locked) mutex.ReleaseMutex(); }
            }
            return failures;
        }

        /// <summary>主程序和独立恢复入口使用同一把锁、同一套冲突检查及回读规则。</summary>
        internal static void RestoreLocked(string directory, string versionKey, string startupFolder, List<string> failures)
        {
            CheckPath(directory);
            string gate = Path.Combine(directory, "Sidetto.StartupGate.exe");
            Attempt(failures, "Run", () =>
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var run = root.OpenSubKey(versionKey + @"\Run", writable: true))
                {
                    if (run != null)
                        foreach (string name in run.GetValueNames())
                            Attempt(failures, name, () => RestoreRun(run, name, gate, directory));
                }
            });
            Attempt(failures, "Startup", () =>
            {
                CheckPath(startupFolder);
                if (Directory.Exists(startupFolder))
                    foreach (string path in Directory.GetFiles(startupFolder, "*.lnk"))
                        Attempt(failures, Path.GetFileName(path), () => RestoreShortcut(path, gate, directory));
            });
            Attempt(failures, "Task", () => PersonalTaskRestore.Restore(directory, failures));
        }

        /// <summary>只还原仍指向本代理的完整 Run 值，保留环境变量和值类型，回读成功后才移除备份。</summary>
        private static void RestoreRun(RegistryKey run, string name, string gate, string directory)
        {
            string raw = run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            string prefix = "\"" + gate + "\" ";
            Guid id;
            if (raw == null || !raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(raw.Substring(prefix.Length), "N", out id)) return;
            var kind = run.GetValueKind(name);
            string stem = Path.Combine(directory, id.ToString("N"));
            string backup = Backup(stem, new[] { ".run", ".expand" });
            var originalKind = backup.EndsWith(".expand", StringComparison.Ordinal) ? RegistryValueKind.ExpandString : RegistryValueKind.String;
            string original = File.ReadAllText(backup);
            if (run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string != raw || run.GetValueKind(name) != kind)
                throw Changed();
            run.SetValue(name, original, originalKind);
            if (run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string != original || run.GetValueKind(name) != originalKind)
                throw Changed();
            Retire(backup);
        }

        /// <summary>仅替换仍指向本代理的快捷方式，先在启动目录暂存并核对，恢复原始字节后再移除备份。</summary>
        private static void RestoreShortcut(string path, string gate, string directory)
        {
            CheckPath(path);
            byte[] before = File.ReadAllBytes(path);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            string target, arguments;
            try
            {
                dynamic link = shell.CreateShortcut(path);
                try { target = (string)link.TargetPath; arguments = (string)link.Arguments; }
                finally { Marshal.FinalReleaseComObject(link); }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            Guid id;
            if (!target.Equals(gate, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(arguments, "N", out id)) return;
            string backup = Backup(Path.Combine(directory, id.ToString("N")), new[] { ".lnk" });
            byte[] original = File.ReadAllBytes(backup);
            string staged = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".stage");
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { file.Write(original, 0, original.Length); file.Flush(true); }
                CheckPath(path);
                if (!File.ReadAllBytes(path).SequenceEqual(before)) throw Changed();
                File.Replace(staged, path, null);
                if (!File.ReadAllBytes(path).SequenceEqual(original)) throw Changed();
                Retire(backup);
            }
            finally { Retire(staged); }
        }

        /// <summary>每个编号只接受一种备份格式，缺失、冲突和目录链接均留给用户处理后重试。</summary>
        internal static string Backup(string stem, string[] supported)
        {
            var files = new[] { ".run", ".expand", ".lnk", ".task" }.Select(ext => stem + ext).Where(File.Exists).ToArray();
            if (files.Length != 1 || !supported.Contains(Path.GetExtension(files[0])) ||
                !supported.Contains(".task") && File.Exists(stem + ".taskref"))
                throw new IOException(Text("原始启动项备份缺失或存在冲突。", "The original startup backup is missing or has conflicting files."));
            CheckPath(files[0]);
            return files[0];
        }

        /// <summary>恢复只访问本机普通文件，拒绝沿目录链接读写其他位置。</summary>
        internal static void CheckPath(string path)
        {
            if (!Dispatcher.LocalPath(path)) throw new IOException(Text("请使用本机磁盘上的恢复入口。", "Use the recovery tool on a local disk."));
            for (string current = path; current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException(Text("恢复位置包含目录链接。", "The recovery path contains a filesystem link."));
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        /// <summary>条目故障只记录名称和错误，不在报告中写入启动命令。</summary>
        private static void Attempt(List<string> failures, string name, Action restore)
        {
            try { restore(); }
            catch (Exception error) when (Recoverable(error)) { failures.Add(name + " — " + error.Message); }
        }

        /// <summary>原登记已恢复后，暂时被占用的备份可以保留，不撤销已成功的恢复。</summary>
        private static void Retire(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>隔离单项访问故障，进程级异常仍交给运行时处理。</summary>
        internal static bool Recoverable(Exception error) => error is IOException || error is UnauthorizedAccessException ||
            error is SecurityException || error is COMException || error is ArgumentException || error is System.Xml.XmlException ||
            error is InvalidDataException || error is System.ComponentModel.Win32Exception || error is NotSupportedException;

        /// <summary>代理的独立恢复界面沿用当前账户保存的语言，主程序已卸载时也能读取。</summary>
        internal static string Text(string chinese, string english)
        {
            string language = CultureInfo.CurrentUICulture.Name;
#if STARTUP_GATE
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Sidetto"))
                {
                    string saved = key == null ? null : key.GetValue("DisplayLanguage") as string;
                    if (saved == "en-US" || saved == "zh-CN") language = saved;
                }
            }
            catch (Exception error) when (Recoverable(error)) { }
#endif
            return language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? english : chinese;
        }

        /// <summary>其他程序改动过登记时，保留备份并提示重新核对。</summary>
        private static IOException Changed() => new IOException(Text("启动项已变化，请重新检查后重试。", "The startup entry changed. Check it and try again."));
    }
}
