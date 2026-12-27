/*
 * 文件职责：还原独立账户交给 Sidetto 的普通登录任务。主程序和卸载后保留的代理共用同一套校验。
 * 恢复边界：只按备份中的完整名称找任务，不遍历系统任务，不创建任务，不修复触发器或提升权限。
 * 备份旁的 .taskref 用于发现丢失或损坏的备份。实际写入还要核对当前身份、实时动作和代理编号。
 */
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace Sidetto.StartupGate
{
    internal static class PersonalTaskRestore
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        private const string GateName = "Sidetto.StartupGate.exe";

        /// <summary>在任务指向代理前，单独记下原始备份的摘要。中途失败也不会覆盖同编号的记录。</summary>
        internal static void Track(string backupPath)
        {
            byte[] digest;
            ReadOriginal(backupPath, out digest);
            string marker = Path.ChangeExtension(backupPath, ".taskref");
            PersonalRestore.CheckPath(marker);
            using (var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(digest, 0, digest.Length);
                file.Flush(true);
            }
        }

        /// <summary>单项开关和卸载恢复都要求原始动作完整，且与登记时写下的摘要一致。</summary>
        internal static void Verify(string backupPath) => VerifiedOriginal(backupPath);

        /// <summary>仅在原动作已经回读成功时退役标记，原始备份由调用方清理。</summary>
        internal static void Forget(string backupPath)
        {
            string marker = Path.ChangeExtension(backupPath, ".taskref");
            PersonalRestore.CheckPath(marker);
            File.Delete(marker);
        }

        /// <summary>从同一份字节核对摘要和解析动作，避免检查后再次打开另一份同名文件。</summary>
        internal static XElement VerifiedOriginal(string path)
        {
            byte[] digest;
            var original = ReadOriginal(path, out digest);
            string marker = Path.ChangeExtension(path, ".taskref");
            PersonalRestore.CheckPath(marker);
            if (new FileInfo(marker).Length != digest.Length || !File.ReadAllBytes(marker).SequenceEqual(digest)) throw Changed();
            return original;
        }

        /// <summary>校验编号、同名异种备份、目标任务路径及原程序，拒绝通过备份嵌套代理。</summary>
        private static XElement ReadOriginal(string path, out byte[] digest)
        {
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out id) ||
                !Path.GetExtension(path).Equals(".task", StringComparison.OrdinalIgnoreCase)) throw Changed();
            string stem = Path.Combine(Path.GetDirectoryName(path), id.ToString("N"));
            string file = PersonalRestore.Backup(stem, new[] { ".task" });
            if (new FileInfo(file).Length > 1024 * 1024) throw Changed();
            byte[] bytes = File.ReadAllBytes(file);
            using (var hash = SHA256.Create()) digest = hash.ComputeHash(bytes);
            XElement original;
            using (var stream = new MemoryStream(bytes))
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true }))
                original = XElement.Load(reader);
            if (original.Name != "Original" || !ValidPath((string)original.Attribute("Folder"), (string)original.Attribute("Name")))
                throw Changed();
            var action = Only(original, "Exec");
            ValidateAction(action);
            ValidateTarget(Environment.ExpandEnvironmentVariables(action.Element(Ns + "Command").Value.Trim('"')));
            return original;
        }

        /// <summary>扫描和恢复共用目标路径检查；应用已卸载时仍能原样恢复，文件不存在不影响核对。</summary>
        internal static void ValidateTarget(string target)
        {
            if (!Dispatcher.LocalPath(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFullPath(target) != target || Path.GetFileName(target).Equals(GateName, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(target).Equals("SideStage.StartupGate.exe", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase))
                throw Changed();
            PersonalRestore.CheckPath(target);
        }

        /// <summary>只接受任务计划程序返回的绝对目录和单个名称，排除系统目录与相对跳转。</summary>
        internal static bool ValidPath(string folder, string name) =>
            !string.IsNullOrWhiteSpace(folder) && folder[0] == '\\' && folder[folder.Length - 1] == '\\' &&
            !folder.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && !folder.Contains(@"\\") &&
            !folder.Contains(@"..") && !folder.Contains(@"\.\") && !folder.Contains("/") &&
            !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." && !name.Contains("/") && !name.Contains("\\");

        /// <summary>验证个人登录任务属于当前账户，不允许改写其他身份的触发器、系统任务或高权限任务。</summary>
        internal static void ValidateTask(XDocument document, string sid)
        {
            var root = document.Root;
            if (root == null || root.Name != Ns + "Task" || string.IsNullOrWhiteSpace(sid)) throw Changed();
            var principal = Only(One(root, "Principals"), "Principal");
            string level = (string)principal.Element(Ns + "RunLevel");
            if (principal.Elements(Ns + "RunLevel").Skip(1).Any() || (level != null && level != "LeastPrivilege") ||
                principal.Element(Ns + "GroupId") != null || principal.Element(Ns + "RequiredPrivileges") != null ||
                One(principal, "LogonType").Value != "InteractiveToken" || !IsCurrent(One(principal, "UserId").Value, sid))
                throw Changed();
            var trigger = Only(One(root, "Triggers"), "LogonTrigger");
            if (trigger.Element(Ns + "UserId") != null && !IsCurrent(One(trigger, "UserId").Value, sid)) throw Changed();
            ValidateAction(Only(One(root, "Actions"), "Exec"));
        }

        /// <summary>登录名只与 Windows 从已确认的当前 SID 得到的完整账户名比较，不解析备份提供的账户。</summary>
        private static bool IsCurrent(string value, string sid)
        {
            if (value.Equals(sid, StringComparison.OrdinalIgnoreCase)) return true;
            if (!value.Contains("\\")) return false;
            try
            {
                var account = new SecurityIdentifier(sid).Translate(typeof(NTAccount));
                return account.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
            }
            catch (IdentityNotMappedException) { return false; }
        }

        /// <summary>需要一个固定程序，参数和工作目录至多各一份，不接受运行时任务变量。</summary>
        private static void ValidateAction(XElement action)
        {
            if (string.IsNullOrWhiteSpace(One(action, "Command").Value) || action.Value.Contains("$(") ||
                action.Elements(Ns + "Arguments").Skip(1).Any() || action.Elements(Ns + "WorkingDirectory").Skip(1).Any() ||
                action.Elements().Any(e => e.HasElements || (e.Name != Ns + "Command" && e.Name != Ns + "Arguments" &&
                    e.Name != Ns + "WorkingDirectory"))) throw Changed();
        }

        /// <summary>按 XML 命名空间查找唯一字段，拒绝缺失和重复项。</summary>
        private static XElement One(XElement parent, string name)
        {
            var element = parent.Element(Ns + name);
            if (element == null || element.ElementsAfterSelf(Ns + name).Any()) throw Changed();
            return element;
        }

        /// <summary>只允许一个指定类型的子元素，避免把多触发器或多动作任务当成单一入口。</summary>
        private static XElement Only(XElement parent, string name)
        {
            if (parent.Elements().Skip(1).Any()) throw Changed();
            return One(parent, name);
        }

        /// <summary>仅在本人代理目录里有任务记录时才访问 Windows，空目录和普通 Run 恢复无需连接任务服务。</summary>
        internal static void Restore(string directory, List<string> failures)
        {
            if (!Directory.Exists(directory)) return;
            var backups = Backups(directory);
            if (backups.Length == 0) return;
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Sidetto", Dispatcher.IndependentDirectory);
            if (!directory.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw Changed();
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (identity.User == null || identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw Changed();
                string sid = identity.User.Value;
                object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                try
                {
                    ((dynamic)service).Connect();
                    RestoreTasks(backups, sid, failures, (folder, name) => Read(service, folder, name),
                        (folder, name, xml) => Update(service, folder, name, xml, sid));
                }
                finally { Marshal.FinalReleaseComObject(service); }
            }
        }

        /// <summary>标记和备份互相补查。如果未标记的 .task 与个人 Run 或快捷方式冲突，由原入口报告一次。</summary>
        internal static string[] Backups(string directory) => Directory.GetFiles(directory)
            .Where(path => path.EndsWith(".task", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".taskref", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.ChangeExtension(path, ".task")).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => File.Exists(Path.ChangeExtension(path, ".taskref")) ||
                !new[] { ".run", ".expand", ".lnk" }.Any(ext => File.Exists(Path.ChangeExtension(path, ext)))).ToArray();

        /// <summary>逐个处理个人任务，单项失败不阻止其余项目；只记录任务名或备份编号，不泄露参数或 XML 内容。</summary>
        internal static void RestoreTasks(string[] backups, string sid, List<string> failures,
            Func<string, string, string> read, Action<string, string, string> update)
        {
            foreach (string path in backups)
            {
                string label = Path.GetFileName(path);
                try
                {
                    XElement backup = VerifiedOriginal(path);
                    string folder = (string)backup.Attribute("Folder");
                    string name = (string)backup.Attribute("Name");
                    label = folder + name;
                    string xml = read(folder, name);
                    var doc = XDocument.Parse(xml);
                    ValidateTask(doc, sid);
                    var live = doc.Root.Element(Ns + "Actions").Element(Ns + "Exec");
                    var original = backup.Element(Ns + "Exec");
                    // 上次写入已成功但回读失败时，不要再次注册同一个任务。
                    bool restored = SameAction(live, original);
                    if (!restored && !MatchesWrapper(live, original, path)) throw Changed();
                    if (!XNode.DeepEquals(VerifiedOriginal(path), backup) || read(folder, name) != xml) throw Changed();
                    if (!restored)
                    {
                        live.ReplaceWith(new XElement(original));
                        update(folder, name, doc.ToString(SaveOptions.DisableFormatting));
                        var result = XDocument.Parse(read(folder, name));
                        ValidateTask(result, sid);
                        if (!SameAction(result.Root.Element(Ns + "Actions").Element(Ns + "Exec"), original)) throw Changed();
                        if (!XNode.DeepEquals(VerifiedOriginal(path), backup)) throw Changed();
                    }
                    Forget(path);
                    File.Delete(path);
                }
                catch (Exception error) when (PersonalRestore.Recoverable(error))
                {
                    failures.Add(label + " — " + PersonalRestore.Text(
                        "登录任务未能恢复，请检查任务和备份后重试。", "Could not restore this logon task. Check the task and backup, then retry."));
                }
            }
        }

        /// <summary>代理只替换启动程序和参数。原工作目录、动作编号或其余字段被改过时不覆盖。</summary>
        internal static bool MatchesWrapper(XElement live, XElement original, string path)
        {
            var wrapper = new XElement(original);
            var command = One(wrapper, "Command");
            command.Value = Path.Combine(Path.GetDirectoryName(path), GateName);
            string id = Path.GetFileNameWithoutExtension(path);
            if (wrapper.Element(Ns + "Arguments") == null) command.AddAfterSelf(new XElement(Ns + "Arguments", id));
            else wrapper.Element(Ns + "Arguments").Value = id;
            return SameAction(live, wrapper);
        }

        /// <summary>备份可能自带命名空间声明，按展开后的 XML 名称、属性和内容比较。</summary>
        private static bool SameAction(XElement left, XElement right)
        {
            var first = new XElement(left);
            var second = new XElement(right);
            first.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
            second.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
            return XNode.DeepEquals(first, second);
        }

        /// <summary>每次重新打开实时任务并核对完整路径，避免 COM 快照掩盖操作期间的变更。</summary>
        private static string Read(object service, string path, string name)
        {
            dynamic folder = ((dynamic)service).GetFolder(path == @"\" ? path : path.TrimEnd('\\'));
            try
            {
                dynamic task = folder.GetTask(name);
                try
                {
                    if (!string.Equals((string)task.Path, path + name, StringComparison.OrdinalIgnoreCase)) throw Changed();
                    return (string)task.Xml;
                }
                finally { Marshal.FinalReleaseComObject(task); }
            }
            finally { Marshal.FinalReleaseComObject(folder); }
        }

        /// <summary>仅更新已有任务，保留访问控制，不触发注册事件，不传入用户密码。</summary>
        private static void Update(object service, string path, string name, string xml, string sid)
        {
            dynamic folder = ((dynamic)service).GetFolder(path == @"\" ? path : path.TrimEnd('\\'));
            try
            {
                const int updateOnly = 4, preserveAcl = 16, ignoreRegistrationTriggers = 32, interactive = 3;
                object updated = folder.RegisterTask(name, xml, updateOnly | preserveAcl | ignoreRegistrationTriggers,
                    sid, null, interactive, null);
                Marshal.FinalReleaseComObject(updated);
            }
            finally { Marshal.FinalReleaseComObject(folder); }
        }

        /// <summary>任务或备份与原登记不一致时，保留现状；错误信息中不含任务参数。</summary>
        private static IOException Changed() => new IOException(PersonalRestore.Text(
            "登录任务或原始备份有变化，请核对后重试。", "The logon task or its backup changed. Check both and try again."));
    }
}
