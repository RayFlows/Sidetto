// 文件职责：主桌面只提交本页个人启动项的编号和开关；实际登记、命令行及备份始终留在目标账户进程。
using Sidetto.StartupGate;

namespace Sidetto.App;

internal enum StartupProfileAction { Scan, Enable, Disable, Restore, Icon }

internal sealed record StartupProfileCommand(StartupProfileAction Action, int Revision, int[] Rows);

/// <summary>只返回可展示的字段。没有命令、文件名参数、图标路径或可用于修改登记的指纹。</summary>
internal sealed record StartupProfileItem(string Name, bool Shortcut, bool? Enabled, bool Blocked, bool Identified, int Reason,
    string? Source = null, string? Detail = null, StartupRepeatPolicy Repeat = StartupRepeatPolicy.Unknown)
{
    private static readonly string[] Reasons = [UiText.WindowsManaged, UiText.DisabledByWindows, UiText.UnknownStartupState,
        UiText.SystemFolder, UiText.SecurityNotification, UiText.MissingTarget, UiText.MissingEntryBackup, UiText.ShortcutOnly,
        UiText.LocalShortcutOnly, UiText.MissingShortcutBackup, UiText.ShortcutUnreadable, UiText.SetupTask,
        UiText.ManagedByPolicy, UiText.SharedEntry, UiText.PackageManaged, UiText.TaskUnreadable, UiText.ElevatedTask,
        UiText.OtherTask, UiText.CompositeTask, UiText.ProtectedAction, UiText.TaskBackupMissing, UiText.StopsExisting,
        UiText.UnknownTaskPolicy, UiText.RuntimeParameters, UiText.WindowsMaintenance, UiText.MicrosoftMaintenance,
        UiText.UserNoAccess, UiText.TaskAccessUnknown, UiText.IndependentTaskReadOnly, UiText.TaskChanged];

    /// <summary>控制字符及方向覆盖符不进入主窗口，超长名称只截取展示部分。</summary>
    private static string Caption(string text) => new(text.Take(256).Where(c =>
        !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());

    /// <summary>个人开关和只读登记分别核实来源。只读登记只传固定分类，不传任务参数、目标路径或指纹。</summary>
    internal static StartupProfileItem From(StartupEntry entry, bool additional = false)
    {
        int reason = entry.ReadOnlyReason == null ? -1 : Math.Max(0, Array.IndexOf(Reasons, entry.ReadOnlyReason));
        if (additional ? IndependentStartupInventory.IsReadOnly(entry) : IndependentStartupTool.IsPersonalTask(entry))
            return new(Caption(entry.DisplayName ?? entry.Name), false, entry.WindowsEnabled, entry.Blocked,
                !additional, reason, entry.Source, Repeat: entry.RepeatPolicy);
        if (!(additional ? IndependentStartupTool.IsAdditional(entry) : StartupRegistrations.IsPersonal(entry)))
            throw new InvalidDataException(UiText.OwnerMismatch);
        return new(Caption(entry.DisplayName ?? entry.Name), entry.Source == "Startup", entry.WindowsEnabled, entry.Blocked,
            entry.Fingerprint != null, reason, additional ? entry.Source : null, additional ? entry.Detail : null);
    }

    /// <summary>按固定来源重新建立 UI 行。编号只在当前这次扫描中有效，不能用于主桌面自身的清单。</summary>
    internal StartupEntry ToEntry(int index)
    {
        if (Name is not { Length: <= 256 } || Reason < -1 || Reason >= Reasons.Length || !Enum.IsDefined(Repeat) ||
            Source != "Task" && Repeat != StartupRepeatPolicy.Unknown)
            throw new InvalidDataException(UiText.IndependentStartupRetry);
        string? number = Identified ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        if (Source is "Task" or "Package")
        {
            if (Detail != null || Shortcut || (Identified
                ? Source != "Task" || !Blocked && (Reason != -1 || Enabled != true)
                : Blocked || Reason == -1 || Source == "Package" && Reasons[Reason] != UiText.PackageManaged))
                throw new InvalidDataException(UiText.IndependentStartupRetry);
            return new(Source, Caption(Name), Source == "Task" ? UiText.ScheduledLogon : UiText.PackageStartup,
                Fingerprint: number, ReadOnlyReason: Reason == -1 ? null : Reasons[Reason], Blocked: Blocked,
                WindowsEnabled: Enabled, RepeatPolicy: Repeat);
        }
        if (Source != null || Detail != null)
        {
            if (Source == null || Detail == null || Shortcut || Blocked || Identified || Reason < 0)
                throw new InvalidDataException(UiText.IndependentStartupRetry);
            var extra = new StartupEntry(Source, Caption(Name), Detail, ReadOnlyReason: Reasons[Reason], WindowsEnabled: Enabled);
            return IndependentStartupTool.IsAdditional(extra) ? extra : throw new InvalidDataException(UiText.IndependentStartupRetry);
        }
        return new(Shortcut ? "Startup" : "CurrentUser", Caption(Name), Shortcut ? "StartupFolder" : "Run (Registry64)",
            Fingerprint: number,
            ReadOnlyReason: Reason == -1 ? null : Reasons[Reason], Blocked: Blocked, WindowsEnabled: Enabled);
    }
}

internal sealed record StartupProfileReply(int Revision, StartupProfileItem[]? Items, int Changed, int Failed, bool Incomplete = false)
{
    /// <summary>主桌面只接收有界的下一版快照和本次计数，扫描失败时保留恢复入口。</summary>
    internal StartupEntry[] Entries(StartupProfileCommand command)
    {
        int limit = command.Action == StartupProfileAction.Restore ? 1 : command.Rows.Length;
        if (Revision != command.Revision + 1 || Changed < 0 || Changed > limit || Failed < 0 || Failed > limit - Changed ||
            Items?.Length > StartupProfileCommands.Limit || Items?.Any(item => item == null) == true)
            throw new InvalidDataException(UiText.IndependentStartupRetry);
        return Items?.Select((item, index) => item.ToEntry(index)).ToArray() ?? [];
    }
}

/// <summary>一个独立账户的普通权限进程持有一份实扫清单，每次修改前复核身份，修改后从 Windows 重新读取。</summary>
internal sealed class StartupProfileCommands(Func<IEnumerable<StartupEntry>> read, Action<StartupRuleBatch> change,
    Func<int> restore, Action requireOwner, Func<IEnumerable<StartupEntry>>? readAdditional = null,
    IndependentStartupInventory? inventory = null)
{
    internal const int Limit = 1024;
    private int _revision;
    private StartupEntry[] _entries = [];
    private StartupEntry[] _additional = [];

    /// <summary>当前进程的账户、HKCU、目录及环境均已由 Windows 加载。这里不能接受路径或需要管理员权限的操作。</summary>
    internal static StartupProfileCommands ForCurrentUser(Action requireOwner)
    {
        var registrations = IndependentStartupTool.Registrations();
        // 目标账户的目录由它自己的 Windows 环境提供。空路径、网络重定向和目录链接都不能作为写入目标。
        PersonalRestore.CheckPath(registrations.GateDirectory);
        // 若尚未创建启动文件夹，仍可读取个人 Run。只取规范位置，不在扫描时创建文件夹。
        PersonalRestore.CheckPath(Dispatcher.PersonalStartupFolder);
        return new(registrations.ReadEntries, batch => batch.Apply(registrations, () =>
        {
            requireOwner();
            return true;
        }), registrations.RestoreAll, requireOwner, () => IndependentStartupTool.ReadAdditional(registrations),
            IndependentStartupInventory.ForUser(registrations));
    }

    /// <summary>图标按同一次扫描的原始行号索取。只读行排在所有个人行之后，不能用来更改登记。</summary>
    internal byte[] ReadIcon(StartupProfileCommand command)
    {
        requireOwner();
        if (command.Action != StartupProfileAction.Icon || command.Revision != _revision ||
            command.Rows is not [int index] || index < 0 || index >= _entries.Length + _additional.Length)
            return [];
        var entry = index < _entries.Length ? _entries[index] : _additional[index - _entries.Length];
        if (entry.IconPath is not { } path) return [];
        try { PersonalRestore.CheckPath(path); }
        catch (Exception error) when (StartupIcon.Unavailable(error)) { return []; }
        using var icon = StartupIcon.Read(path);
        return StartupIcon.Pixels(icon);
    }

    /// <summary>拒绝旧页面、重复编号和越界请求。批量操作只针对本次明确选中的行，不扩大到新增项目。</summary>
    internal StartupProfileReply Execute(StartupProfileCommand command)
    {
        requireOwner();
        bool toggle = command.Action is StartupProfileAction.Enable or StartupProfileAction.Disable;
        if (!Enum.IsDefined(command.Action) || command.Action == StartupProfileAction.Icon ||
            command.Revision != _revision || command.Rows == null ||
            command.Rows.Length > _entries.Length || toggle != (command.Rows.Length > 0) ||
            command.Rows.Distinct().Count() != command.Rows.Length ||
            command.Rows.Any(row => row < 0 || row >= _entries.Length))
            throw new InvalidDataException(UiText.IndependentStartupRetry);
        int changed = 0, failed = 0;
        if (toggle)
        {
            var batch = new StartupRuleBatch(command.Rows.Select(i => _entries[i]), command.Action == StartupProfileAction.Enable);
            if (batch.Candidates.Length != command.Rows.Length) throw new InvalidDataException(UiText.EntryChanged);
            change(batch);
            changed = batch.Changed.Count;
            failed = command.Rows.Length - changed;
        }
        else if (command.Action == StartupProfileAction.Restore)
        {
            failed = restore() == 0 ? 0 : 1;
        }
        requireOwner();
        _entries = [];
        _additional = [];
        StartupProfileItem[]? items = null;
        bool incomplete = false;
        try
        {
            var extended = inventory?.Read(command.Action == StartupProfileAction.Scan) ?? [];
            incomplete = inventory?.Incomplete == true;
            var entries = read().Concat(extended.Where(IndependentStartupTool.IsPersonalTask)).Take(Limit + 1).ToArray();
            if (entries.Length > Limit) throw new InvalidDataException(UiText.IncompleteScan);
            items = entries.Select(row => StartupProfileItem.From(row)).ToArray();
            _entries = entries;
            var extra = (readAdditional?.Invoke() ?? []).Concat(extended.Where(IndependentStartupInventory.IsReadOnly))
                .Take(Limit - entries.Length + 1).ToArray();
            if (extra.Length + entries.Length > Limit) { incomplete = true; extra = extra[..^1]; }
            items = [.. items, .. extra.Select(row => StartupProfileItem.From(row, additional: true))];
            _additional = extra;
        }
        catch (Exception error) when (StartupRuleBatch.Recoverable(error))
        {
            incomplete = true;
            // 扫描失败不能阻止“恢复原样”，也不能继续沿用上次扫描的编号。
        }
        requireOwner();
        return new(++_revision, items, changed, failed, incomplete);
    }
}
