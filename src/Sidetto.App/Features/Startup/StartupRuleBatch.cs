/*
 * 文件职责：为侧栏的批量开关制定变更清单，逐项记录回读结果、失败原因和待确认的账户修复。
 * 计数约定：已在目标状态和只读项目计入跳过。只有从 Windows 回读成功才计入成功。
 */
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Xml;

namespace Sidetto.App;

internal sealed class StartupRuleBatch
{
    internal sealed record Repair(StartupEntry Entry, string Previous, string Current)
    {
        /// <summary>确认窗口展示完整任务路径及两端账户，便于区分同名应用的不同入口。</summary>
        public override string ToString() => $"{Entry.Detail.TrimEnd('\\')}\\{Entry.Name}   {Previous} → {Current}";
    }

    internal StartupEntry[] Candidates { get; }
    internal List<StartupEntry> Changed { get; } = [];
    internal List<string> Failures { get; } = [];
    internal Exception? FirstFailure { get; private set; }
    internal List<Repair> Repairs { get; } = [];
    internal int Skipped { get; private set; }
    internal bool Allowed { get; }

    /// <summary>根据同一份清单计算确认前的影响范围，实际写入仍须逐项核验。</summary>
    internal StartupRuleBatch(IEnumerable<StartupEntry> items, bool allowed, bool switchesOnly = false)
    {
        Allowed = allowed;
        var rows = items.ToArray();
        Candidates = rows.Where(item => item.Blocked == allowed && item.Fingerprint != null &&
            (item.ReadOnlyReason == null || allowed && !switchesOnly)).ToArray();
        Skipped = rows.Length - Candidates.Length;
    }

    /// <summary>首次执行暂存需要修复的项目。独立账户每次新增规则前复核会话，身份失效就停止整批写入。</summary>
    internal void Apply(StartupRegistrations registrations, Func<bool>? verifyIndependent = null)
    {
        for (int index = 0; index < Candidates.Length; index++)
        {
            try { Change(registrations, Candidates[index], null, collectRepairs: true, verifyIndependent); }
            catch (InvalidOperationException error) when (verifyIndependent != null)
            {
                FirstFailure ??= error;
                Failures.Add(error.Message);
                Skipped += Candidates.Length - index - 1;
                break;
            }
        }
    }

    /// <summary>仅对明确勾选的任务重试，未勾选及取消修复均算跳过。</summary>
    internal void FinishRepairs(StartupRegistrations registrations, IReadOnlySet<Repair> approved)
    {
        foreach (var repair in Repairs)
        {
            if (approved.Contains(repair)) Change(registrations, repair.Entry, repair.Previous, collectRepairs: false);
            else Skipped++;
        }
    }

    /// <summary>与单项开关共享写入和回读。失败信息只记录任务名和系统原因。</summary>
    private void Change(StartupRegistrations registrations, StartupEntry item, string? previous, bool collectRepairs,
        Func<bool>? verifyIndependent = null)
    {
        try
        {
            Changed.Add(verifyIndependent == null
                ? registrations.SetAllowed(item, Allowed, previous)
                : IndependentStartupTool.Change(registrations, item, verifyIndependent));
        }
        catch (StartupTriggerRepairRequired repair) when (collectRepairs)
        { Repairs.Add(new(item, repair.Previous, repair.Current)); }
        catch (Exception error) when (Recoverable(error))
        {
            FirstFailure ??= error;
            Failures.Add(string.Format(UiText.Detail, $"{item.Detail}\\{item.Name}", error.Message));
        }
    }

    /// <summary>隔离可归因于单个登记、备份或系统访问的故障，进程级错误照常传播。</summary>
    internal static bool Recoverable(Exception error) => error is IOException or UnauthorizedAccessException
        or SecurityException or COMException or Win32Exception or ArgumentException or XmlException or InvalidDataException;
}
