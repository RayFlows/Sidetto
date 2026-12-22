/*
 * 文件职责：在高级设置的启动项子页中维护自动扫描开关、手动刷新和最近结果。
 * 生命周期：仅管理员窗口可以进入或启动扫描。首次进入时建立完整缓存，离开子页后仍可完成。
 */
using System.Diagnostics;
using System.Text.Json;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly StartupInventory _startupInventory;
    private StartupSnapshot? _startupSnapshot;
    private Button? _startupInventoryRow;
    private PaperScrollPage? StartupPage => _drawerEntry == _startupInventoryRow ? _drawerChild : null;
    private Label? _startupScanStatus;
    private PaperInfoButton? _startupPrivilegeWarning;
    private TableLayoutPanel? _startupEntries;
    private SettingsActionRow? _scanNow;
    private SettingsActionRow? _openAllStartup, _closeAllStartup;
    private bool _changingStartupItems;
    private bool _scanningStartupItems;
    /// <summary>扫描和修改不能并行，按钮状态与操作入口使用同一个忙碌判断。</summary>
    internal bool StartupItemsBusy => _scanningStartupItems || _changingStartupItems;
    private string? _startupScanNotice;
    private bool _showReadOnly;

    /// <summary>进入启动项子页。有快照时立即展示；首次进入时建立清单，之后可随时手动刷新。</summary>
    private void OpenStartupInventory(object? sender, EventArgs e)
    {
        if (_restricted || _administrator != true) return;
        LeaveDrawerPage();
        var preferences = _startupInventory.Preferences();
        _startupSnapshot ??= _startupInventory.Cached();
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
        var toggle = new SettingsSwitch(UiText.ScanOnStartup, _bodyFont) { Checked = preferences.OnLaunch };
        automatic.AddRow(toggle);
        toggle.CheckedChanged += (_, _) =>
        {
            try { _startupInventory.SavePreferences(new(toggle.Checked)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _startupScanNotice = UiText.ScanSaveError;
                UpdateStartupScanStatus();
            }
        };
        content.Controls.Add(automatic);
        content.Controls.Add(SectionHeading(UiText.StartOnSignIn));
        content.Controls.Add(SettingsCaption.Footnote(UiText.StartupHint, _labelFont));
        var bulk = new SettingsList();
        _openAllStartup = new SettingsActionRow(UiText.EnableAll, _bodyFont, async (_, _) => await SetAllStartupAsync(true));
        _closeAllStartup = new SettingsActionRow(UiText.DisableAll, _bodyFont, async (_, _) => await SetAllStartupAsync(false));
        bulk.AddRow(_openAllStartup);
        bulk.AddRow(_closeAllStartup);
        content.Controls.Add(bulk);
        _startupEntries = StartupStack();
        content.Controls.Add(_startupEntries);
        content.ResumeLayout(true);
        ShowDrawerPage(_startupInventoryRow!, page, () =>
        {
            RenderStartupItems();
            UpdateStartupScanStatus();
        });
        if (_startupSnapshot == null && _startupScanNotice == null) _ = ScanStartupItemsAsync();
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
        if (_restricted || _administrator != true || StartupItemsBusy) return;
        _startupSnapshot ??= _startupInventory.Cached();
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or TimeoutException or System.ComponentModel.Win32Exception or InvalidDataException)
        {
            if (lifetime.IsCancellationRequested) return;
            _startupScanNotice = UiText.ScanRetry;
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
        _startupEntries!.Enabled = idle;
        _openAllStartup!.Enabled = idle && _startupSnapshot != null && new StartupRuleBatch(_startupSnapshot.Items, true).Candidates.Length > 0;
        _closeAllStartup!.Enabled = idle && _startupSnapshot != null && new StartupRuleBatch(_startupSnapshot.Items, false).Candidates.Length > 0;
        var previous = _startupSnapshot == null ? "" : string.Format(UiText.LastScan, _startupSnapshot.Completed.LocalDateTime, _startupSnapshot.Items.Count());
        _startupScanStatus!.Text = string.Join(Environment.NewLine, new[] { _startupScanNotice, previous }.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>从确认时的快照逐项提交。写入在后台执行，结束后一次更新列表、摘要和失败明细。</summary>
    private async Task SetAllStartupAsync(bool allowed)
    {
        if (_restricted || _administrator != true || _startupSnapshot == null || StartupItemsBusy) return;
        var batch = new StartupRuleBatch(_startupSnapshot.Items, allowed);
        if (batch.Candidates.Length == 0) return;
        string title = allowed ? UiText.EnableAll : UiText.DisableAll;
        if (!PaperDialog.Confirm(this, string.Format(UiText.BatchTitle, title),
            string.Format(allowed ? UiText.RestoreBatch : UiText.BlockBatch, batch.Candidates.Length, batch.Skipped), title)) return;
        _changingStartupItems = true;
        _startupScanNotice = string.Format(UiText.ProcessingStartup, batch.Candidates.Length);
        UpdateStartupScanStatus();
        var registrations = _startupInventory.Registrations;
        try
        {
            await Task.Run(() => batch.Apply(registrations));
            if (IsDisposed || Disposing) return;
            if (batch.Repairs.Count != 0)
            {
                var approved = ConfirmStartupRepairs(this, batch.Repairs);
                await Task.Run(() => batch.FinishRepairs(registrations, approved));
            }
            if (IsDisposed || Disposing) return;
            _startupSnapshot = _startupInventory.Remember(_startupSnapshot!, batch.Changed);
            _startupScanNotice = string.Format(UiText.BatchSummary, title, batch.Changed.Count, batch.Skipped, batch.Failures.Count);
            AppendLog(_startupScanNotice, batch.Failures.Count == 0 ? LogLevel.Info : LogLevel.Warning);
            foreach (string failure in batch.Failures) AppendLog(failure, LogLevel.Warning);
            RenderStartupItems();
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex))
        {
            _startupScanNotice = string.Format(UiText.Rescan, ex.Message);
            AppendLog(_startupScanNotice, LogLevel.Warning);
        }
        finally
        {
            _changingStartupItems = false;
            if (!IsDisposed && !Disposing) UpdateStartupScanStatus();
        }
        // 有过期登记时以新扫描纠正该行，同时保留这一批的完成摘要。
        if (batch.Failures.Count > 0 && !IsDisposed && !Disposing) await ScanStartupItemsAsync(_startupScanNotice);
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
        if (StartupPage is not { } page || _startupSnapshot == null) return;
        var position = page.CapturePosition();
        var entries = _startupEntries!;
        entries.SuspendLayout();
        try
        {
            while (entries.Controls.Count > 0) entries.Controls[0].Dispose();
            var items = _startupSnapshot.Items.OrderBy(item => item.DisplayName ?? item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var controls = new SettingsList();
            controls.SuspendLayout();
            foreach (var item in items.Where(item => item.ReadOnlyReason == null || item.Blocked))
            {
                StartupEntry current = item;
                controls.AddRow(new StartupAppRow(item, _bodyFont, _labelFont, _commandHints, row => ChangeStartupRule(row, ref current)));
            }
            entries.Controls.Add(controls);
            controls.ResumeLayout(true);
            if (controls.RowCount == 0) entries.Controls.Add(SettingsCaption.Footnote(UiText.NoEditableItems, _labelFont));
            var readOnly = items.Where(item => item.ReadOnlyReason != null && !item.Blocked).ToArray();
            if (readOnly.Length > 0)
            {
                var system = new SettingsList();
                system.SuspendLayout();
                string caption = _showReadOnly ? UiText.HideReadOnly : string.Format(UiText.ShowReadOnly, readOnly.Length);
                system.AddRow(new SettingsActionRow(caption, _bodyFont, (_, _) =>
                { _showReadOnly = !_showReadOnly; RenderStartupItems(); }, disclosure: !_showReadOnly));
                if (_showReadOnly)
                    foreach (var item in readOnly) system.AddRow(new StartupAppRow(item, _bodyFont, _labelFont, _commandHints, _ => { }));
                entries.Controls.Add(system);
                system.ResumeLayout(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            entries.Controls.Add(SettingsCaption.Footnote(UiText.ReadStartupFailed, _labelFont));
            AppendLog(string.Format(UiText.ReadStartupError, ex.Message), LogLevel.Warning);
        }
        finally
        {
            entries.ResumeLayout(true);
            // 子页已经可见时，分组的初次布局可能发生在滚动区分配最终宽度之前。
            entries.PerformLayout();
            page.RestorePosition(position);
        }
    }

    /// <summary>成功写入并回读后才移动滑块。目标已被其他程序更新时，保留它的新登记并刷新界面。</summary>
    private void ChangeStartupRule(StartupAppRow row, ref StartupEntry current)
    {
        if (_restricted || _administrator != true) return;
        try
        {
            var registrations = _startupInventory.Registrations;
            try { current = registrations.SetAllowed(current, current.Blocked); }
            catch (StartupTriggerRepairRequired repair)
            {
                if (!PaperDialog.Confirm(this, UiText.RepairTasks,
                    string.Format(UiText.FixTaskPrompt, current.DisplayName ?? current.Name, repair.Previous, repair.Current),
                    UiText.RepairApply)) return;
                current = registrations.SetAllowed(current, current.Blocked, repair.Previous);
            }
            row.Checked = !current.Blocked;
            _startupSnapshot = _startupInventory.Remember(_startupSnapshot!, current);
            // 旧托管登记恢复后可能成为只读项，按刚回读的 Windows 状态重新分组。
            if (current.ReadOnlyReason != null) RenderStartupItems();
            _startupScanNotice = null;
            UpdateStartupScanStatus();
            AppendLog(string.Format(UiText.Detail, current.Name, current.Blocked ? UiText.SkipNext : UiText.EntryRestored));
        }
        catch (Exception error) when (StartupRuleBatch.Recoverable(error))
        {
            AppendLog(string.Format(UiText.ChangeFailed, current.Name, error.Message), LogLevel.Warning);
            if (error is UnauthorizedAccessException or System.Security.SecurityException
                or System.ComponentModel.Win32Exception { NativeErrorCode: 5 } || error.HResult == unchecked((int)0x80070005))
            {
                _startupScanNotice = string.Format(UiText.ChangeDenied, current.DisplayName ?? current.Name);
                UpdateStartupScanStatus();
            }
            else _ = ScanStartupItemsAsync();
        }
    }
}
