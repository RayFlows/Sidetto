/*
 * 文件职责：在高级设置的启动项子页中维护自动扫描开关、手动刷新和最近结果。
 * 生命周期：仅管理员窗口可以进入或启动扫描。首次进入时建立完整缓存，离开子页后仍可完成。
 */
using System.Diagnostics;
using System.Text.Json;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly IStartupInventory _startupInventory;
    private StartupSnapshot? _startupSnapshot;
    private StartupScanPreferences? _startupPreferences;
    private Button? _startupInventoryRow;
    private PaperScrollPage? StartupPage => _drawerEntry == _startupInventoryRow && _drawerChild is not IndependentStartupPage
        ? _drawerChild : null;
    private Label? _startupScanStatus;
    private PaperInfoButton? _startupPrivilegeWarning;
    private StartupAppList? _startupEntries;
    private SettingsActionRow? _scanNow;
    private SettingsSwitch? _scanOnStartup;
    private StartupBulkActions? _startupBulk;
    private bool _changingStartupItems;
    private bool _scanningStartupItems;
    /// <summary>扫描和修改不能并行，按钮状态与操作入口使用同一个忙碌判断。</summary>
    internal bool StartupItemsBusy => _scanningStartupItems || _changingStartupItems;
    private string? _startupScanNotice;

    // 按 SID 防止快速切页重复验证同一份密码。中断或失败后，需主动加载一次才会恢复自动加载。
    private readonly HashSet<string> _pausedStartupLoads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>只有主动点启动项页签才可以按该账户的选择自动加载，导航返回、刷新和登录不触发。</summary>
    private void OpenIndependentStartup(bool clickedTab)
    {
        var target = new StartupProfileAccess(_accounts.Desktop, _accounts.Selected, _accounts.Binding);
        void RequireCurrent()
        {
            if (_administrator != true || !_access.Independent) throw new InvalidOperationException(UiText.OwnerMismatch);
            target.Require(_accounts);
        }
        var preference = _preferencesSid == target.Account.Sid ? _connectionPreferences as AccountConnectionPreferences : null;
        var page = new IndependentStartupPage(target, _bodyFont, _labelFont, _commandHints, _homeSaved, RequireCurrent,
            () => _vault.ReadForConnection(_accounts), StartupProfilePipe.OpenAsync, preference, _pausedStartupLoads);
        ShowDrawerPage(_startupInventoryRow!, page);
        if (clickedTab) page.OnTabOpened();
    }

    /// <summary>进入启动项子页。有快照时立即展示；首次进入时建立清单，之后可随时手动刷新。</summary>
    private void OpenStartupInventory(object? sender, EventArgs e)
    {
        if (!_access.DesktopStartup(_administrator == true)) return;
        LeaveDrawerPage();
        var page = new PaperScrollPage();
        var content = StartupStack();
        content.SuspendLayout();
        page.SetPageContent(content);
        content.Controls.Add(SectionHeading(UiText.ScanSettings, compact: true));
        var manual = new SettingsList();
        _scanNow = new SettingsActionRow(UiText.ScanNow, _bodyFont, async (_, _) => await ScanStartupItemsAsync());
        manual.AddRow(_scanNow);
        content.Controls.Add(manual);
        _startupScanStatus = SettingsCaption.Footnote("", _labelFont);
        content.Controls.Add(_startupScanStatus);
        var automatic = new SettingsList();
        _scanOnStartup = new SettingsSwitch(UiText.ScanOnStartup, _bodyFont) { Checked = _startupPreferences?.OnLaunch == true };
        automatic.AddRow(_scanOnStartup);
        _scanOnStartup.CheckedChanged += SaveStartupPreferences;
        content.Controls.Add(automatic);
        content.Controls.Add(SectionHeading(UiText.StartOnSignIn));
        content.Controls.Add(SettingsCaption.Footnote(UiText.StartupHint, _labelFont));
        _startupBulk = new StartupBulkActions(_bodyFont, batch => ApplyStartupAsync(batch), RestoreStartupAsync);
        content.Controls.Add(_startupBulk.View);
        _startupEntries = new StartupAppList(page, _bodyFont, _labelFont, _commandHints,
            async row => await ApplyStartupAsync(new StartupRuleBatch([row.Entry], row.Entry.Blocked), row),
            expanded: _startupEntries?.Expanded == true);
        content.Controls.Add(_startupEntries);
        content.ResumeLayout(true);
        ShowDrawerPage(_startupInventoryRow!, page, () =>
        {
            RenderStartupItems();
            UpdateStartupScanStatus();
        });
        _ = InitializeStartupInventoryAsync(onLaunch: false);
    }

    /// <summary>启动与首次开页共享一次后台读取。初始化期间重新进入页面只绑定现有任务的结果。</summary>
    private async Task InitializeStartupInventoryAsync(bool onLaunch = true)
    {
        if (!_access.DesktopStartup(_administrator == true) || StartupItemsBusy) return;
        if (!onLaunch && _startupPreferences != null && (_startupSnapshot != null || _startupScanNotice != null)) return;
        _scanningStartupItems = true;
        UpdateStartupScanStatus();
        bool autoScan;
        try
        {
            _startupPreferences ??= await Task.Run(_startupInventory.Preferences);
            if (IsDisposed || Disposing) return;
            autoScan = onLaunch && _startupPreferences.OnLaunch;
            if (!autoScan && StartupPage == null) return;
            if (_startupSnapshot == null && _startupScanNotice == null)
            {
                _startupSnapshot = await Task.Run(_startupInventory.Cached);
                if (IsDisposed || Disposing) return;
                RenderStartupItems();
            }
        }
        finally
        {
            _scanningStartupItems = false;
            if (!IsDisposed && !Disposing) UpdateStartupScanStatus();
        }
        if (autoScan || StartupPage != null && _startupSnapshot == null && _startupScanNotice == null)
            await ScanStartupItemsAsync();
    }

    /// <summary>保存时禁止重入，结束后以最后成功保存的状态更新当前页面，而非原来可能已释放的控件。</summary>
    private async void SaveStartupPreferences(object? sender, EventArgs e)
    {
        if (StartupItemsBusy || !_access.DesktopStartup(_administrator == true) || StartupPage == null ||
            sender != _scanOnStartup || _scanOnStartup == null || _startupPreferences == null ||
            _startupPreferences.OnLaunch == _scanOnStartup.Checked) return;
        var value = new StartupScanPreferences(_scanOnStartup.Checked);
        _changingStartupItems = true;
        UpdateStartupScanStatus();
        try
        {
            await Task.Run(() => _startupInventory.SavePreferences(value));
            _startupPreferences = value;
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex))
        { _startupScanNotice = UiText.ScanSaveError; }
        finally
        {
            _changingStartupItems = false;
            if (!IsDisposed && !Disposing) UpdateStartupScanStatus();
        }
    }

    /// <summary>创建随侧栏可用宽度和 DPI 调整的单列内容区。</summary>
    private static TableLayoutPanel StartupStack()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, ColumnCount = 1
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }

    /// <summary>启动与手动入口共用一次完整扫描；合并并发请求，扫描并写入成功后替换当前列表。</summary>
    private async Task ScanStartupItemsAsync(string? completedNotice = null)
    {
        if (!_access.DesktopStartup(_administrator == true) || StartupItemsBusy) return;
        _scanningStartupItems = true;
        _startupScanNotice = UiText.Scanning;
        UpdateStartupScanStatus();
        var lifetime = _updateLifetime.Token;
        var elapsed = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() => _startupInventory.ScanAsync(lifetime), lifetime);
            if (lifetime.IsCancellationRequested) return;
            _startupSnapshot = result;
            _startupScanNotice = completedNotice;
            RenderStartupItems();
            AppendLog(string.Format(UiText.ScanComplete, result.Items.Count(), elapsed.Elapsed.TotalSeconds));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is JsonException or TimeoutException or InvalidOperationException)
        {
            if (lifetime.IsCancellationRequested) return;
            _startupScanNotice = completedNotice == null ? UiText.ScanRetry : completedNotice + Environment.NewLine + UiText.ScanRetry;
            AppendLog(string.Format(UiText.ScanError, ex.Message), LogLevel.Warning);
        }
        finally
        {
            _scanningStartupItems = false;
            if (!lifetime.IsCancellationRequested) UpdateStartupScanStatus();
        }
    }

    /// <summary>显示当前操作、最近成功时间和数量。离开子页后跳过已释放的控件。</summary>
    private void UpdateStartupScanStatus()
    {
        if (StartupPage == null) return;
        bool idle = !StartupItemsBusy;
        _scanNow!.Enabled = idle;
        _scanOnStartup!.Enabled = idle && _startupPreferences != null;
        if (idle && _startupPreferences != null) _scanOnStartup.Checked = _startupPreferences.OnLaunch;
        _startupEntries!.Enabled = idle;
        if (idle) _startupBulk!.Update(_startupSnapshot?.Items);
        else _startupBulk!.Suspend();
        var previous = _startupSnapshot == null ? "" : string.Format(UiText.LastScan, _startupSnapshot.Completed.LocalDateTime, _startupSnapshot.Items.Count());
        _startupScanStatus!.Text = string.Join(Environment.NewLine, new[] { _startupScanNotice, previous }.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>单项和批量共享忙碌状态与后台提交。单项成功后只刷新该行，切换页面后则以新快照重建列表。</summary>
    private async Task ApplyStartupAsync(StartupRuleBatch batch, StartupAppRow? row = null)
    {
        if (!_access.DesktopStartup(_administrator == true) || _startupSnapshot == null || StartupItemsBusy ||
            StartupPage is not { } page || row?.IsDisposed == true || batch.Candidates.Length == 0) return;
        var single = row == null ? null : batch.Candidates.Single();
        bool rescan = false;
        _changingStartupItems = true;
        _startupScanNotice = string.Format(UiText.ProcessingStartup, batch.Candidates.Length);
        UpdateStartupScanStatus();
        try
        {
            _startupSnapshot = await _startupInventory.ApplyAsync(_startupSnapshot, batch, ConfirmRepairs);
            if (IsDisposed || Disposing) return;
            if (single == null)
            {
                _startupScanNotice = StartupBulkActions.Summary(batch);
                AppendLog(_startupScanNotice, batch.Failures.Count == 0 ? LogLevel.Info : LogLevel.Warning);
                foreach (string failure in batch.Failures) AppendLog(failure, LogLevel.Warning);
                rescan = batch.Failures.Count != 0;
                RenderStartupItems();
            }
            else
            {
                _startupScanNotice = null;
                if (batch.FirstFailure is { } error)
                {
                    AppendLog(string.Format(UiText.ChangeFailed, single.Name, error.Message), LogLevel.Warning);
                    if (error is UnauthorizedAccessException or System.Security.SecurityException
                        or System.ComponentModel.Win32Exception { NativeErrorCode: 5 } || error.HResult == unchecked((int)0x80070005))
                        _startupScanNotice = string.Format(UiText.ChangeDenied, single.DisplayName ?? single.Name);
                    else rescan = true;
                }
                else if (batch.Changed.SingleOrDefault() is { } changed)
                {
                    // 回读后变成只读时需要重新分组。修复取消时不改动原行。
                    if (changed.ReadOnlyReason != null || StartupPage != page || row!.IsDisposed) RenderStartupItems();
                    else row.ApplyReadback(changed);
                    AppendLog(string.Format(UiText.Detail, changed.Name, changed.Blocked ? UiText.SkipNext : UiText.EntryRestored));
                }
            }
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        {
            if (IsDisposed || Disposing) return;
            // 登记可能已经写入，不能让失效快照继续驱动开关。
            _startupSnapshot = null;
            RenderStartupItems();
            rescan = true;
            _startupScanNotice = string.Format(UiText.Rescan, ex.Message);
            AppendLog(_startupScanNotice, LogLevel.Warning);
        }
        finally
        {
            _changingStartupItems = false;
            if (!IsDisposed && !Disposing) UpdateStartupScanStatus();
        }
        // 有过期登记时以新扫描纠正该行，同时保留这一批的完成摘要。
        if (rescan && !IsDisposed && !Disposing) await ScanStartupItemsAsync(_startupScanNotice);

        // 用户离开原页或身份变化后，不再弹出修复提示或重试写入。
        IReadOnlySet<StartupRuleBatch.Repair> ConfirmRepairs(List<StartupRuleBatch.Repair> repairs)
        {
            bool Available() => !IsDisposed && !Disposing && StartupPage == page && _access.DesktopStartup(_administrator == true);
            if (!Available()) return new HashSet<StartupRuleBatch.Repair>();
            var approved = single == null ? ConfirmStartupRepairs(this, repairs) : ConfirmSingleRepair(this, repairs.Single());
            if (!Available()) approved.Clear();
            return approved;
        }
    }

    /// <summary>单项仍显示具体任务和更换前后的账户，确认结果仅适用于该条修复。</summary>
    private static HashSet<StartupRuleBatch.Repair> ConfirmSingleRepair(IWin32Window owner, StartupRuleBatch.Repair repair) =>
        PaperDialog.Confirm(owner, UiText.RepairTasks, string.Format(UiText.FixTaskPrompt,
            repair.Entry.DisplayName ?? repair.Entry.Name, repair.Previous, repair.Current), UiText.RepairApply) ? [repair] : [];

    /// <summary>从实际登记恢复本账户的全部托管入口，包括未在快照中显示的项。独立账户由助手单独处理。</summary>
    private async Task RestoreStartupAsync()
    {
        if (!_access.DesktopStartup(_administrator == true) || StartupItemsBusy || StartupPage == null) return;
        _changingStartupItems = true;
        _startupScanNotice = UiText.RestoringStartupApps;
        UpdateStartupScanStatus();
        try
        {
            int result = await Task.Run(_startupInventory.RestoreOriginal);
            if (IsDisposed || Disposing) return;
            _startupScanNotice = StartupBulkActions.RestoreSummary(_startupInventory.GateDirectory, result);
            AppendLog(_startupScanNotice, result == 0 ? LogLevel.Info : LogLevel.Warning);
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        {
            if (IsDisposed || Disposing) return;
            _startupScanNotice = string.Format(UiText.ChangeFailed, UiText.RestoreAllStartupApps, ex.Message);
            AppendLog(_startupScanNotice, LogLevel.Warning);
        }
        finally
        {
            _changingStartupItems = false;
            _startupSnapshot = null;
        }
        if (IsDisposed || Disposing) return;
        RenderStartupItems();
        UpdateStartupScanStatus();
        await ScanStartupItemsAsync(_startupScanNotice);
    }

    /// <summary>批量选择只针对本次任务和旧账户。默认全部未选，取消后保留每个原触发器。</summary>
    internal static HashSet<StartupRuleBatch.Repair> ConfirmStartupRepairs(IWin32Window owner, List<StartupRuleBatch.Repair> repairs)
    {
        using var dialog = new PaperDialog(Program.DisplayName, UiText.RepairTasks,
            UiText.RepairTasksHint, width: 520);
        var list = new CheckedListBox { Dock = DockStyle.Top, CheckOnClick = true, HorizontalScrollbar = true,
            AccessibleName = UiText.TasksNeedingRepair, IntegralHeight = false, BorderStyle = BorderStyle.None,
            BackColor = PaperFieldSurface.Paper, ForeColor = PaperFieldSurface.Ink,
            Height = Math.Min(8, repairs.Count) * (dialog.Font.Height + 4) + 20, Margin = new Padding(0, 12, 0, 0) };
        foreach (var repair in repairs) list.Items.Add(repair, false);
        dialog.AddOptions(list);
        dialog.AddConfirmation(UiText.ApplySelected, UiText.SkipAll);
        return dialog.ShowDialog(owner) == DialogResult.OK ? list.CheckedItems.Cast<StartupRuleBatch.Repair>().ToHashSet() : [];
    }

    /// <summary>可操作应用排在最前。只读登记可展开查看，每条展示其来源和保留原因。</summary>
    private void RenderStartupItems()
    {
        if (StartupPage == null) return;
        var entries = _startupEntries!;
        try { entries.Render(_startupSnapshot?.Items); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            entries.Controls.Add(SettingsCaption.Footnote(UiText.ReadStartupFailed, _labelFont));
            AppendLog(string.Format(UiText.ReadStartupError, ex.Message), LogLevel.Warning);
        }
    }
}
