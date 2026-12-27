/*
 * 文件职责：读取并调整当前用户普通权限的登录计划任务，只替换一个明确的 EXE 动作。
 * 保留内容：重新读取任务定义，保留触发器、工作目录、条件和权限。任务由原账户运行，
 * 代理在放行时等待应用结束并返回退出码。系统目录、多动作、其他账户及提权任务只读。
 */
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Sidetto.StartupGate;

namespace Sidetto.App;

/// <summary>恢复或迁移时核对代理引用。未能查遍任务时，调用方必须保留旧代理和备份。</summary>
internal interface IStartupTaskSurvey : IDisposable
{
    /// <summary>访问引用代理的任务，返回本次枚举是否完整。</summary>
    bool VisitManaged(Action<StartupEntry> restore, List<string> failures, bool legacy, HashSet<string>? confirmed);
}

internal sealed class StartupTaskRules : IStartupTaskSurvey
{
    private readonly Lazy<object> _service = new(Connect);
    private dynamic Service => _service.Value;
    private readonly string _sid;
    private readonly string _account;
    private readonly string _directory;
    private readonly bool _protectedStore;
    private readonly bool _independent;
    private readonly string? _legacyDirectory;
    private string Gate => Path.Combine(_directory, StartupRegistrations.GateName);
    private string? PreviousGate => _legacyDirectory == null ? null : Path.Combine(_legacyDirectory, StartupRegistrations.LegacyGateName);
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>固定当前身份。仅解析已有 XML 时不连接计划任务服务。</summary>
    internal StartupTaskRules(string directory, bool protectedStore = false, string? legacyDirectory = null, bool independent = false)
    {
        if (independent && (protectedStore || legacyDirectory != null || Path.GetFileName(directory) != Dispatcher.IndependentDirectory))
            throw new ArgumentException(UiText.OwnerMismatch);
        _independent = independent;
        if (protectedStore && !directory.Equals(ProtectedStartupStore.Location, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(UiText.ProtectedTask);
        _protectedStore = protectedStore;
        _directory = directory;
        _legacyDirectory = protectedStore ? ProtectedStartupStore.LegacyLocation : legacyDirectory ??
            (directory == StartupRegistrations.DefaultGateDirectory ? StartupRegistrations.LegacyGateDirectory : null);
        using var user = WindowsIdentity.GetCurrent();
        _sid = user.User!.Value;
        _account = user.Name;
    }

    /// <summary>在第一次访问实际任务时连接。连接失败也要释放已创建的 COM 对象。</summary>
    private static object Connect()
    {
        object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        try
        {
            ((dynamic)service).Connect();
            return service;
        }
        catch
        {
            Marshal.FinalReleaseComObject(service);
            throw;
        }
    }

    /// <summary>按现有清单中的完整路径取实时定义，无法查询的登记保留只读状态。</summary>
    internal StartupEntry Inspect(StartupEntry seed)
    {
        // 服务不可用应使整次扫描失败，不能用全部只读的清单覆盖有效快照。
        _ = _service.Value;
        try { return WithTask(seed, (_, task) => ReadTask(seed, task, XDocument.Parse((string)task.Xml))); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return seed with { Fingerprint = null, WindowsEnabled = null, RepeatPolicy = StartupRepeatPolicy.Unknown,
                ReadOnlyReason = IsProtected(seed.Detail) ? MaintenanceReason(seed.Detail) : UiText.TaskUnreadable };
        }
    }

    /// <summary>先识别任务的用途与运行账户，再核对实际修改任务的权限。两种账户可以不同。</summary>
    private StartupEntry ReadTask(StartupEntry seed, dynamic task, XDocument doc)
    {
        var entry = Describe(seed, doc, (bool)task.Enabled);
        if (entry.ReadOnlyReason != null && !entry.Blocked) return entry;
        try
        {
            const int ownerGroupDacl = 7;
            string acl = task.GetSecurityDescriptor(ownerGroupDacl);
            bool ordinary = StartupTaskAccess.CanWrite(acl);
            if (_protectedStore)
            {
                if (ordinary && !entry.Blocked) return entry with { ReadOnlyReason = UiText.StandardTask, Fingerprint = null };
                if (!StartupElevation.IsAdministrator()) return entry with { ReadOnlyReason = UiText.TaskAdmin, Fingerprint = null };
                return StartupTaskAccess.CanWrite(acl, ordinary: false) ? entry
                    : entry with { ReadOnlyReason = UiText.AdminNoAccess, Fingerprint = null };
            }
            if (ordinary && !entry.RequiresAdmin) return entry;
            return entry with { ReadOnlyReason = UiText.UserNoAccess, Fingerprint = null,
                RequiresAdmin = !entry.Blocked };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or System.ComponentModel.Win32Exception
            or ArgumentException or System.Security.SecurityException)
        { return entry with { ReadOnlyReason = UiText.TaskAccessUnknown, Fingerprint = null }; }
    }

    /// <summary>只有单次登录触发、单个普通 EXE 动作、当前交互用户三者同时成立时才允许托管。</summary>
    internal StartupEntry Describe(StartupEntry seed, XDocument doc, bool enabled)
    {
        var root = doc.Root!;
        var triggers = root.Element(Ns + "Triggers")?.Elements().ToArray() ?? [];
        var logonTriggers = triggers.Where(trigger => trigger.Name == Ns + "LogonTrigger").ToArray();
        // 一个任务可有多个登录触发器，其中任意一个启用即可。任务总开关优先。
        bool loginEnabled = enabled && logonTriggers.Any(trigger => (bool?)trigger.Element(Ns + "Enabled") != false);
        var policy = (string?)root.Element(Ns + "Settings")?.Element(Ns + "MultipleInstancesPolicy") switch
        {
            null or "IgnoreNew" => StartupRepeatPolicy.IgnoreNew,
            "Parallel" => StartupRepeatPolicy.Parallel,
            "Queue" => StartupRepeatPolicy.Queue,
            "StopExisting" => StartupRepeatPolicy.StopExisting,
            _ => StartupRepeatPolicy.Unknown
        };
        seed = seed with { WindowsEnabled = loginEnabled, RepeatPolicy = policy, RequiresAdmin = _protectedStore,
            ReadOnlyReason = null, Blocked = false, LegacyGate = false };
        if (IsProtected(seed.Detail))
            return seed with { ReadOnlyReason = MaintenanceReason(seed.Detail), Fingerprint = null, Blocked = false };
        var principals = root.Element(Ns + "Principals")?.Elements().ToArray() ?? [];
        var principal = principals.Length == 1 ? principals[0] : null;
        var actions = root.Element(Ns + "Actions")?.Elements().ToArray() ?? [];
        var exec = actions.Length == 1 && actions[0].Name == Ns + "Exec" ? actions[0] : null;
        var user = (string?)principal?.Element(Ns + "UserId");
        string? reason = (string?)principal?.Element(Ns + "RunLevel") == "HighestAvailable" ? UiText.ElevatedTask
            : !string.Equals(user, _sid, StringComparison.OrdinalIgnoreCase) && !string.Equals(user, _account, StringComparison.OrdinalIgnoreCase)
                || (string?)principal?.Element(Ns + "LogonType") != "InteractiveToken" ? UiText.OtherTask
            : triggers.Length != 1 || triggers[0].Name != Ns + "LogonTrigger" || exec == null ? UiText.CompositeTask : null;
        string target = ((string?)exec?.Element(Ns + "Command") ?? "").Trim('"');
        string args = (string?)exec?.Element(Ns + "Arguments") ?? "";
        if (!_protectedStore && (target.Equals(Path.Combine(ProtectedStartupStore.Location, StartupRegistrations.GateName), StringComparison.OrdinalIgnoreCase) ||
            target.Equals(Path.Combine(ProtectedStartupStore.LegacyLocation, StartupRegistrations.LegacyGateName), StringComparison.OrdinalIgnoreCase)))
            return seed with { RequiresAdmin = true, ReadOnlyReason = UiText.ProtectedAction, Fingerprint = null };
        if (_protectedStore && (target.Equals(Path.Combine(StartupRegistrations.DefaultGateDirectory, StartupRegistrations.GateName), StringComparison.OrdinalIgnoreCase) ||
            target.Equals(Path.Combine(StartupRegistrations.LegacyGateDirectory, StartupRegistrations.LegacyGateName), StringComparison.OrdinalIgnoreCase)))
            return seed with { ReadOnlyReason = UiText.StandardRestore, Fingerprint = null };
        bool legacy = target.Equals(PreviousGate, StringComparison.OrdinalIgnoreCase);
        bool managed = reason == null && (legacy || target.Equals(Gate, StringComparison.OrdinalIgnoreCase)) && Guid.TryParseExact(args, "N", out _);
        if (managed)
        {
            seed = seed with { LegacyGate = legacy };
            if (_protectedStore) ProtectedStartupStore.Validate(false, legacy);
            XElement? backup;
            try { backup = ReadBackup(args, seed); }
            catch (Exception error) when (_independent && StartupRuleBatch.Recoverable(error)) { backup = null; }
            if (backup == null) return seed with { Blocked = true, Fingerprint = null, ReadOnlyReason = UiText.TaskBackupMissing };
            if (_independent && !PersonalTaskRestore.MatchesWrapper(exec!, backup, BackupPath(args)))
                return seed with { Fingerprint = null, ReadOnlyReason = UiText.TaskChanged };
            target = ((string?)backup.Element(Ns + "Command") ?? "").Trim('"');
        }
        // Windows 在启动代理前已处理旧实例。已托管的旧登记仍允许还原原动作。
        if (policy == StartupRepeatPolicy.StopExisting)
            reason ??= UiText.StopsExisting;
        if (policy == StartupRepeatPolicy.Unknown) reason ??= UiText.UnknownTaskPolicy;
        target = Environment.ExpandEnvironmentVariables(target);
        reason ??= StartupRegistrations.TargetReason(target, Dispatcher.LocalPath(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (exec?.Value.Contains("$(", StringComparison.Ordinal) == true) reason ??= UiText.RuntimeParameters;
        if (!loginEnabled) reason ??= UiText.DisabledByWindows;
        // 独立账户不修复外部触发器。开关、回读及卸载恢复必须认可完全相同的任务和原动作。
        if (_independent && (reason == null || managed))
        {
            try
            {
                if (!PersonalTaskRestore.ValidPath(seed.Detail, seed.Name)) throw new IOException(UiText.InvalidTaskPath);
                PersonalTaskRestore.ValidateTask(doc, _sid);
                PersonalTaskRestore.ValidateTarget(target);
            }
            catch (Exception error) when (StartupRuleBatch.Recoverable(error) || error is NotSupportedException)
            {
                return seed with { Fingerprint = null, ReadOnlyReason = UiText.IndependentTaskReadOnly };
            }
        }
        return seed with { IconPath = Dispatcher.LocalPath(target) ? target : seed.IconPath, Blocked = managed, ReadOnlyReason = reason,
            Fingerprint = StartupRegistrations.Hash(doc.ToString(SaveOptions.DisableFormatting)),
            DisplayName = reason == null && seed.Name.Length > 20 ? StartupRegistrations.ProductName(target) : null };
    }

    /// <summary>提交前再次核验完整定义，使用仅更新标志并保留已有权限，不重新触发登记事件。</summary>
    internal StartupEntry Change(StartupEntry snapshot, bool allowed, Func<string> prepare, string? confirmedTriggerUser = null,
        bool migrate = false)
    {
        if (_independent && (migrate || confirmedTriggerUser != null || !IndependentStartupTool.IsPersonalTask(snapshot) ||
            StartupElevation.IsAdministrator())) throw new IOException(UiText.OwnerMismatch);
        return WithTask(snapshot, (folder, task) =>
        {
            string raw = task.Xml;
            var doc = XDocument.Parse(raw);
            StartupEntry live = ReadTask(snapshot, task, doc);
            StartupRegistrations.Verify(snapshot, live, allowed);
            if (_protectedStore != live.RequiresAdmin) throw new IOException(UiText.AccessChanged);
            if (!migrate && !_independent) ApplyTriggerRepair(doc, confirmedTriggerUser);
            var action = doc.Root!.Element(Ns + "Actions")!.Element(Ns + "Exec")!;
            string id;
            if (migrate)
            {
                if (!live.LegacyGate || !allowed) throw new IOException(UiText.TaskChanged);
                id = action.Element(Ns + "Arguments")!.Value;
                _ = prepare();
                StartupRegistrations.CopyBackup(BackupPath(id, true), BackupPath(id));
                action.Element(Ns + "Command")!.Value = Gate;
            }
            else if (allowed)
            {
                id = action.Element(Ns + "Arguments")!.Value;
                action.ReplaceWith(ReadBackup(id, snapshot) ?? throw new IOException(UiText.NoActionBackup));
            }
            else
            {
                id = prepare();
                var original = new XElement("Original", new XAttribute("Folder", snapshot.Detail), new XAttribute("Name", snapshot.Name), new XElement(action));
                StartupRegistrations.WriteNew(BackupPath(id), Encoding.UTF8.GetBytes(original.ToString(SaveOptions.DisableFormatting)));
                if (_independent) PersonalTaskRestore.Track(BackupPath(id));
                action.Element(Ns + "Command")!.Value = Gate;
                if (action.Element(Ns + "Arguments") is { } args) args.Value = id;
                else action.Element(Ns + "Command")!.AddAfterSelf(new XElement(Ns + "Arguments", id));
            }
            {
                // 从服务重新打开，防止用已经被厂商更新的旧 COM 快照提交。
                var latest = Inspect(snapshot);
                StartupRegistrations.Verify(snapshot, latest, allowed);
                if (_independent)
                {
                    if (!IndependentStartupTool.IsPersonalTask(latest)) throw new IOException(UiText.AccessChanged);
                    PersonalTaskRestore.Verify(BackupPath(id));
                }
                const int updateOnly = 4, preserveAcl = 16, ignoreRegistrationTriggers = 32, interactive = 3;
                object updated = folder.RegisterTask(snapshot.Name, doc.ToString(SaveOptions.DisableFormatting),
                    updateOnly | preserveAcl | ignoreRegistrationTriggers, _sid, null, interactive, null);
                Marshal.FinalReleaseComObject(updated);
            }
            var result = WithTask(snapshot, (_, updated) =>
            {
                var actual = XDocument.Parse((string)updated.Xml);
                if (!XNode.DeepEquals(ActionContent(actual), ActionContent(doc)))
                    throw new IOException(UiText.VerifyActionError);
                return ReadTask(snapshot, updated, actual);
            });
            if (migrate && (!result.Blocked || result.LegacyGate || result.Fingerprint == null))
                throw new IOException(UiText.VerifyBackupError);
            if (_independent && (result.Blocked == allowed || !allowed && result.Fingerprint == null))
                throw new IOException(UiText.VerifyBackupError);
            if (allowed && !migrate)
            {
                if (_independent) PersonalTaskRestore.Forget(BackupPath(id));
                StartupRegistrations.Retire(BackupPath(id, snapshot.LegacyGate));
            }
            return result;
        });
    }

    /// <summary>动作从独立备份转入任务时可能自带 xmlns 声明。比较展开后的 XML 名称、属性和内容。</summary>
    private static XElement ActionContent(XDocument document)
    {
        var actions = new XElement(document.Root!.Element(Ns + "Actions")!);
        actions.DescendantsAndSelf().Attributes().Where(attribute => attribute.IsNamespaceDeclaration).Remove();
        return actions;
    }

    /// <summary>所有通过个人任务核验的登记都按同一规则解析登录触发器。只有 Windows 无法映射且用户确认旧值时才修复。</summary>
    internal void ApplyTriggerRepair(XDocument doc, string? confirmedTriggerUser) =>
        ApplyTriggerRepair(doc, confirmedTriggerUser, _sid, _account, ResolveTriggerUser);

    /// <summary>不把身份查询暂时失败当作旧账户不存在。可映射的触发器始终保留原值。</summary>
    internal static void ApplyTriggerRepair(XDocument doc, string? confirmedTriggerUser, string sid, string account,
        Action<string> resolve)
    {
        var trigger = doc.Root!.Element(Ns + "Triggers")?.Element(Ns + "LogonTrigger")?.Element(Ns + "UserId");
        string? triggerUser = (string?)trigger;
        if (string.IsNullOrWhiteSpace(triggerUser) || string.Equals(triggerUser, sid, StringComparison.OrdinalIgnoreCase)
            || string.Equals(triggerUser, account, StringComparison.OrdinalIgnoreCase)) return;
        try { resolve(triggerUser); }
        catch (IdentityNotMappedException)
        {
            if (!string.Equals(confirmedTriggerUser, triggerUser, StringComparison.Ordinal))
                throw new StartupTriggerRepairRequired(triggerUser, account);
            trigger!.Value = sid;
        }
    }

    /// <summary>由 Windows 双向核对登录名或 SID，保留查询失败的具体原因。</summary>
    private static void ResolveTriggerUser(string triggerUser)
    {
        if (triggerUser.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            _ = new SecurityIdentifier(triggerUser).Translate(typeof(NTAccount));
        else _ = new NTAccount(triggerUser).Translate(typeof(SecurityIdentifier));
    }

    /// <summary>独立检查每份备份和实时任务；随后在可见任务中补查丢失备份或被移动的引用。</summary>
    public bool VisitManaged(Action<StartupEntry> restore, List<string> failures, bool legacy, HashSet<string>? confirmed)
    {
        string directory = legacy ? _legacyDirectory! : _directory;
        string gate = legacy ? PreviousGate! : Gate;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.task") : [])
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            try
            {
                var backup = XElement.Load(file);
                if ((string?)backup.Attribute("Name") is not { } name || (string?)backup.Attribute("Folder") is not { } folder)
                    throw new InvalidDataException(UiText.TaskNotFound);
                var seed = new StartupEntry("Task", name, folder);
                WithTask(seed, (_, task) => { Check(seed, task); return true; });
            }
            catch (Exception error) when (error.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003))
            { /* 原任务已被应用移除。 */ }
            catch (Exception error) when (StartupRuleBatch.Recoverable(error)) { failures.Add(string.Format(UiText.Detail, Path.GetFileName(file), error.Message)); }
        }
        bool complete = true;
        dynamic root = Service.GetFolder(@"\");
        try { Walk(root); }
        finally { Marshal.FinalReleaseComObject(root); }
        return complete;

        // 先匹配实时动作再读取备份。即使厂商重用同名任务，也不会覆盖其新动作。
        void Check(StartupEntry seed, dynamic task)
        {
            string path = task.Path;
            if (!visited.Add(path)) return;
            var doc = XDocument.Parse((string)task.Xml);
            bool matches = doc.Descendants(Ns + "Command").Any(e => e.Value.Trim('"').Equals(gate, StringComparison.OrdinalIgnoreCase));
            if (!matches && (confirmed == null || !doc.Descendants(Ns + "Command").Any(e =>
                e.Value.Trim('"').Equals(Gate, StringComparison.OrdinalIgnoreCase)))) return;
            var item = ReadTask(seed, task, doc);
            if (!item.Blocked || item.Fingerprint == null)
                throw new IOException(string.Format(UiText.HelperInUse, path, item.ReadOnlyReason ?? UiText.DefinitionChanged));
            if (matches) restore(item);
            if (confirmed != null && Guid.TryParseExact((string?)doc.Root?.Element(Ns + "Actions")?.Element(Ns + "Exec")?
                .Element(Ns + "Arguments"), "N", out var id)) confirmed.Add(id.ToString("N") + ".task");
        }

        // 不可读的无关目录只阻止代理清理；已知托管任务的读取失败在上一步单独报告。
        void Walk(dynamic folder)
        {
            VisitCollection(() => folder.GetTasks(1), task =>
            {
                string path = task.Path;
                string name = task.Name;
                Check(new StartupEntry("Task", name, path[..^name.Length]), task);
            });
            VisitCollection(() => folder.GetFolders(0), child =>
            {
                string path = child.Path;
                if (!IsProtected(path + "\\")) Walk(child);
            });
        }

        // Windows 的 COM 集合从 1 计数，每个对象在访问结束时立即释放。
        void VisitCollection(Func<dynamic> open, Action<dynamic> visit)
        {
            try
            {
                dynamic collection = open();
                try
                {
                    int count = collection.Count;
                    for (int i = 1; i <= count; i++)
                    {
                        try
                        {
                            dynamic item = collection.Item(i);
                            try { visit(item); }
                            finally { Marshal.FinalReleaseComObject(item); }
                        }
                        catch (Exception error) when (StartupRuleBatch.Recoverable(error))
                        {
                            complete = false;
                            if (error is IOException or InvalidDataException) failures.Add(error.Message);
                        }
                    }
                }
                finally { Marshal.FinalReleaseComObject(collection); }
            }
            catch (Exception error) when (StartupRuleBatch.Recoverable(error)) { complete = false; }
        }
    }

    /// <summary>核对备份中记录的路径，防止同名任务互相还原。</summary>
    private XElement? ReadBackup(string id, StartupEntry seed)
    {
        string path = BackupPath(id, seed.LegacyGate);
        if (!File.Exists(path)) return null;
        var backup = _independent ? PersonalTaskRestore.VerifiedOriginal(path) : XElement.Load(path);
        return (string?)backup.Attribute("Folder") == seed.Detail && (string?)backup.Attribute("Name") == seed.Name
            ? backup.Element(Ns + "Exec") : null;
    }

    /// <summary>只用有效 GUID 定位代理目录中的任务备份。</summary>
    private string BackupPath(string id, bool legacy = false) =>
        Path.Combine(legacy ? _legacyDirectory! : _directory, Guid.ParseExact(id, "N").ToString("N") + ".task");

    /// <summary>微软的系统任务目录整体由 Windows 维护。</summary>
    private static bool IsProtected(string folder) => folder.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);

    /// <summary>区分 Windows 系统维护与 Office 等微软产品的维护任务。</summary>
    private static string MaintenanceReason(string folder) => folder.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase)
        ? UiText.WindowsMaintenance : UiText.MicrosoftMaintenance;

    /// <summary>以本机任务文件夹和单个登记名打开任务，使用结束立即释放这次查询的 COM 引用。</summary>
    private T WithTask<T>(StartupEntry item, Func<dynamic, dynamic, T> work)
    {
        if (!item.Detail.StartsWith('\\') || item.Detail.Contains("..") || item.Name.IndexOfAny(['\\', '/']) >= 0) throw new IOException(UiText.InvalidTaskPath);
        // PowerShell 返回带尾分隔符的目录；计划任务 COM 接口只在根目录接受这个分隔符。
        string folderPath = item.Detail == @"\" ? item.Detail : item.Detail.TrimEnd('\\');
        dynamic folder = Service.GetFolder(folderPath);
        try
        {
            dynamic task = folder.GetTask(item.Name);
            try
            {
                if (_independent && !string.Equals((string)task.Path, item.Detail + item.Name, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(UiText.InvalidTaskPath);
                return work(folder, task);
            }
            finally { Marshal.FinalReleaseComObject(task); }
        }
        finally { Marshal.FinalReleaseComObject(folder); }
    }

    /// <summary>释放本轮查询使用的计划任务服务连接。</summary>
    public void Dispose()
    {
        if (_service.IsValueCreated) Marshal.FinalReleaseComObject(_service.Value);
    }
}

/// <summary>通知界面旧登录用户无法解析，必须取得用户对本次账户修复的明确同意。</summary>
internal sealed class StartupTriggerRepairRequired(string previous, string current) : IOException(UiText.InvalidLogonUser)
{
    internal string Previous { get; } = previous;
    internal string Current { get; } = current;
}
