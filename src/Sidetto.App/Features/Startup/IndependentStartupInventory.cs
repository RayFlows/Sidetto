// 文件职责：在独立账户自己的普通权限进程中补查登录任务和应用包。主桌面设置页和子会话助手共用。
using System.Text.Json;

namespace Sidetto.App;

internal sealed class IndependentStartupInventory(Func<StartupInventory.ScanOutput> query, Func<StartupEntry[], StartupEntry[]> inspect)
{
    private StartupInventory.ScanOutput? _scan;
    internal bool Incomplete { get; private set; }

    /// <summary>后台工作进程只用自己的身份和代理目录；给管道回读及发送清单预留时间。</summary>
    internal static IndependentStartupInventory ForUser(StartupRegistrations registrations) => new(
        () => registrations.SupportsIndependentTasks && !StartupElevation.IsAdministrator()
            ? StartupInventory.QueryAsync(default, 35).GetAwaiter().GetResult()
            : throw new InvalidOperationException(UiText.OwnerMismatch),
        seeds =>
        {
            using var tasks = new StartupTaskRules(registrations.GateDirectory, independent: true);
            return seeds.Select(tasks.Inspect).ToArray();
        });

    /// <summary>只在主动扫描时重新枚举；切换后用任务位置回读最新定义，绝不把上次的可写判断当授权。</summary>
    internal StartupEntry[] Read(bool refresh)
    {
        if (refresh)
        {
            _scan = null;
            try { _scan = query(); }
            catch (Exception error) when (Unavailable(error)) { }
        }
        Incomplete = _scan == null || _scan.Incomplete;
        if (_scan == null) return [];
        var seeds = _scan.Entries.Take(StartupProfileCommands.Limit).Select(item =>
            new StartupEntry("Task", item.Name, item.Detail, item.IconPath)).ToArray();
        Incomplete |= seeds.Length != _scan.Entries.Length;
        StartupEntry[] tasks;
        try { tasks = seeds.Length == 0 ? [] : inspect(seeds); }
        catch (Exception error) when (Unavailable(error))
        {
            Incomplete = true;
            tasks = seeds.Select(seed => seed with { ReadOnlyReason = UiText.TaskUnreadable }).ToArray();
        }
        return [.. tasks.Select(ForDisplay), .. _scan.Packages.Values.SelectMany(items => items)];
    }

    /// <summary>受保护、其他身份或无法核验的任务保留可见状态和原因，移除全部修改能力。</summary>
    private static StartupEntry ForDisplay(StartupEntry task) => IndependentStartupTool.IsPersonalTask(task) ? task :
        task with { RequiresAdmin = false, LegacyGate = false, Blocked = false, Fingerprint = null,
            ReadOnlyReason = task.ReadOnlyReason ?? UiText.IndependentTaskReadOnly };

    /// <summary>只读项目不接受命令、指纹或恢复请求。</summary>
    internal static bool IsReadOnly(StartupEntry item) =>
        item is { Source: "Task" or "Package", RequiresAdmin: false, LegacyGate: false, Blocked: false,
            Fingerprint: null, ReadOnlyReason: not null } &&
        (item.Source == "Task" || item.ReadOnlyReason == UiText.PackageManaged);

    /// <summary>单独隔离查询服务不可用、超时和损坏的返回内容，保留 Run、快捷方式及恢复入口。</summary>
    private static bool Unavailable(Exception error) => StartupRuleBatch.Recoverable(error) ||
        error is TimeoutException or JsonException or NotSupportedException or InvalidOperationException or FormatException;
}
