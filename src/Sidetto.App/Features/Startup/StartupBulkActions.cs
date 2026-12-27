// 文件职责：让主桌面启动项页面和独立账户助手共用批量开关、作用范围提示和恢复确认。
namespace Sidetto.App;

internal sealed class StartupBulkActions
{
    private readonly SettingsActionRow _enable, _disable, _restore;
    private StartupEntry[] _entries = [];
    internal SettingsList View { get; } = new();

    /// <summary>三个操作沿用同一组设置行；确认后由各自的账户入口复查权限并执行。</summary>
    internal StartupBulkActions(Font font, Func<StartupRuleBatch, Task> apply, Func<Task> restore)
    {
        _enable = new(UiText.EnableAll, font, async (_, _) => await ToggleAsync(true));
        _disable = new(UiText.DisableAll, font, async (_, _) => await ToggleAsync(false));
        _restore = new(UiText.RestoreAllStartupApps, font, async (_, _) =>
        {
            if (PaperDialog.Confirm(PaperDialog.FindDialogOwner(View), UiText.RestoreAllStartupApps,
                    UiText.RestoreAllStartupDetails, UiText.RestoreAllStartupApps) && !View.IsDisposed && _restore!.Enabled)
                await restore();
        });
        View.AddRow(_enable);
        View.AddRow(_disable);
        View.AddRow(_restore);
        Suspend();

        async Task ToggleAsync(bool allowed)
        {
            var entries = _entries;
            var batch = new StartupRuleBatch(entries, allowed, switchesOnly: true);
            if (batch.Candidates.Length == 0) return;
            string title = allowed ? UiText.EnableAll : UiText.DisableAll;
            if (PaperDialog.Confirm(PaperDialog.FindDialogOwner(View), string.Format(UiText.BatchTitle, title),
                    string.Format(allowed ? UiText.RestoreBatch : UiText.BlockBatch, batch.Candidates.Length, batch.Skipped),
                    title) && !View.IsDisposed && entries == _entries)
                await apply(batch);
        }
    }

    /// <summary>读写期间暂停三种操作，同时撤下旧的批量确认范围。</summary>
    internal void Suspend()
    {
        _entries = [];
        _enable.Enabled = _disable.Enabled = _restore.Enabled = false;
    }

    /// <summary>全开、全关需要已核实的列表。恢复只处理真实登记，没有快照或扫描失败时也可以重试。</summary>
    internal void Update(IEnumerable<StartupEntry>? entries, bool verified = true)
    {
        _entries = entries?.ToArray() ?? [];
        _enable.Enabled = verified && _entries.Any(item => item is { Blocked: true, ReadOnlyReason: null, Fingerprint: not null });
        _disable.Enabled = verified && _entries.Any(item => item is { Blocked: false, ReadOnlyReason: null, Fingerprint: not null });
        _restore.Enabled = true;
    }

    /// <summary>批量操作统计只计算经过回读核实的更改。</summary>
    internal static string Summary(StartupRuleBatch batch) => string.Format(UiText.BatchSummary,
        batch.Allowed ? UiText.EnableAll : UiText.DisableAll, batch.Changed.Count, batch.Skipped, batch.Failures.Count);

    /// <summary>恢复失败时给出对应账户的报告路径，保留原备份以便重试。</summary>
    internal static string RestoreSummary(string gateDirectory, int result) => result == 0
        ? UiText.StartupAppsRestored
        : string.Format(UiText.StartupRestoreFailed, Path.Combine(gateDirectory, "restore-errors.txt"));
}
