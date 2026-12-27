// 文件职责：在独立账户自己的普通权限进程中管理个人启动项，核实会话后另列只读来源，不扫描主桌面缓存。
namespace Sidetto.App;

internal sealed class IndependentStartupEditor : PaperDialog
{
    private readonly StartupRegistrations _registrations;
    private readonly IndependentStartupInventory _inventory;
    private readonly Func<bool> _verified;
    private readonly ToolTip _hints = new();
    private readonly Font _caption = TheatreTypography.Create(9);
    private readonly PaperScrollPage _page = new() { Dock = DockStyle.Fill };
    private readonly Panel _body = new() { Dock = DockStyle.Top, Height = 340, Margin = new Padding(0, 10, 0, 0) };
    private readonly SettingsCaption _state;
    private readonly Button _scan;
    private readonly StartupBulkActions _bulk;
    private readonly StartupAppList _list;
    private StartupEntry[] _entries = [];
    private bool _writing;
    private bool _canEdit;

    /// <summary>主窗口从不创建这个窗口；独立工具打开后再异步读取当前用户的登录入口。</summary>
    internal IndependentStartupEditor(string user, StartupRegistrations registrations, Func<bool> verified)
        : base(Program.DisplayName, UiText.StartupApps + " · " + user, UiText.IndependentStartupScope, 440)
    {
        _registrations = registrations;
        _inventory = IndependentStartupInventory.ForUser(registrations);
        _verified = verified;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        _state = SettingsCaption.Footnote(UiText.Scanning, _caption);
        _state.Dock = DockStyle.Top;
        _bulk = new StartupBulkActions(Font, ApplyBatchAsync, () => ApplyBatchAsync(null));
        _list = new StartupAppList(_page, Font, _caption, _hints, ChangeOne);
        _page.SetPageContent(_list);
        _body.Controls.Add(_page);
        _body.Controls.Add(_bulk.View);
        _body.Controls.Add(_state);
        AddOptions(_body);
        var close = AddAction(UiText.Close, DialogResult.Cancel);
        close.Click += (_, _) => Close();
        CancelButton = close;
        _scan = AddAction(UiText.ScanNow, DialogResult.None);
        _scan.Click += async (_, _) => await ScanAsync();
        Shown += async (_, _) => await ScanAsync();
        FormClosing += (_, e) => { if (_writing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
    }

    /// <summary>只在经主桌面核实的子会话内开放新规则。普通登录时仅能还原这个工具曾经托管的入口。</summary>
    internal async Task ScanAsync()
    {
        if (_writing || !_scan.Enabled) return;
        await RefreshListAsync();
    }

    /// <summary>单独回读快照，避免把“恢复成功但列表刷新失败”误报为恢复失败。</summary>
    private async Task RefreshListAsync(string? notice = null)
    {
        _scan.Enabled = _page.Enabled = false;
        _bulk.Suspend();
        _state.Text = UiText.Scanning;
        try
        {
            var result = await Task.Run(() =>
            {
                bool verified = _verified();
                var items = _registrations.ReadEntries();
                if (verified) items = items.Concat(IndependentStartupTool.ReadAdditional(_registrations))
                    .Concat(_inventory.Read(refresh: notice == null));
                return (verified, entries: items.ToArray());
            });
            if (IsDisposed || Disposing) return;
            Present(result.verified, result.entries);
            if (notice != null) _state.Text = notice;
            if (result.verified && _inventory.Incomplete)
                _state.Text += (_state.Text.Length == 0 ? "" : Environment.NewLine) + UiText.IncompleteScan;
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        {
            if (IsDisposed || Disposing) return;
            _canEdit = false;
            _entries = [];
            _list.Render(null);
            _bulk.Update(null, verified: false);
            _state.Text = (notice == null ? "" : notice + Environment.NewLine) + string.Format(UiText.ScanError, ex.Message);
        }
        finally { if (!IsDisposed && !Disposing) _scan.Enabled = true; }
    }

    /// <summary>只读状态显示原因。每一行持有自己的扫描记录，防止同名登记混用。</summary>
    internal void Present(bool verified, IEnumerable<StartupEntry> items)
    {
        _canEdit = verified;
        _entries = items.Where(item => StartupRegistrations.IsPersonal(item) || IndependentStartupTool.IsPersonalTask(item)
            ? verified || item.Blocked
            : verified && (IndependentStartupTool.IsAdditional(item) || IndependentStartupInventory.IsReadOnly(item))).ToArray();
        _list.Render(verified || _entries.Length > 0 ? _entries : null);
        _page.Enabled = true;
        _state.Text = !verified ? UiText.IndependentStartupUnavailable : "";
        _bulk.Update(_entries, _canEdit);
    }

    /// <summary>仅提交点击行的原始登记。还原后不再可编辑的行立即按实际状态重新分组。</summary>
    private async void ChangeOne(StartupAppRow row)
    {
        if (_writing || !_scan.Enabled || row.IsDisposed) return;
        var current = row.Entry;
        int index = Array.IndexOf(_entries, current);
        if (index < 0 || !(StartupRegistrations.IsPersonal(current) || IndependentStartupTool.IsPersonalTask(current))
            || !_canEdit && !current.Blocked) return;
        _writing = true;
        _scan.Enabled = _page.Enabled = false;
        _bulk.Suspend();
        try
        {
            var changed = await Task.Run(() => IndependentStartupTool.Change(_registrations, current, _verified));
            if (IsDisposed) return;
            _entries[index] = changed;
            if (!_canEdit || changed.ReadOnlyReason != null || current.ReadOnlyReason != null)
                Present(_canEdit, _entries);
            else row.ApplyReadback(changed);
            _state.Text = string.Format(UiText.Detail, changed.Name, changed.Blocked ? UiText.SkipNext : UiText.EntryRestored);
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        {
            if (!IsDisposed) _state.Text = string.Format(UiText.ChangeFailed, current.Name, ex.Message);
        }
        finally
        {
            _writing = false;
            if (!IsDisposed)
            {
                _scan.Enabled = _page.Enabled = true;
                _bulk.Update(_entries, _canEdit);
            }
        }
    }

    /// <summary>开关只针对已确认的清单；恢复原样则从实际托管入口还原，主桌面未运行时同样可用。</summary>
    private async Task ApplyBatchAsync(StartupRuleBatch? batch)
    {
        if (_writing || !_scan.Enabled || batch != null && !_canEdit) return;
        _writing = true;
        _scan.Enabled = _page.Enabled = false;
        _bulk.Suspend();
        _state.Text = batch == null ? UiText.RestoringStartupApps : string.Format(UiText.ProcessingStartup, batch.Candidates.Length);
        string notice;
        try
        {
            notice = await Task.Run(() =>
            {
                if (batch == null)
                    return StartupBulkActions.RestoreSummary(_registrations.GateDirectory, _registrations.RestoreAll());
                batch.Apply(_registrations, _verified);
                return StartupBulkActions.Summary(batch) +
                    (batch.Failures.Count == 0 ? "" : Environment.NewLine + batch.Failures[0]);
            });
        }
        catch (Exception ex) when (StartupRuleBatch.Recoverable(ex) || ex is InvalidOperationException)
        { notice = string.Format(UiText.Rescan, ex.Message); }
        finally { _writing = false; }
        if (!IsDisposed && !Disposing) await RefreshListAsync(notice);
    }

    /// <summary>释放工具窗口专用的字体和悬停提示。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { _hints.Dispose(); _caption.Dispose(); }
        base.Dispose(disposing);
    }
}
