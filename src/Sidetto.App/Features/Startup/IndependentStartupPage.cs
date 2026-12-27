// 文件职责：在主桌面的账户设置中加载选中独立账户的个人启动项。离开此页即关闭通道并清空本次输入。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class IndependentStartupPage : PaperScrollPage
{
    private readonly StartupProfileAccess _target;
    private readonly Action _requireCurrent;
    private readonly Func<WindowsChildSessionCredentials?> _readSaved;
    private readonly Func<StartupProfileAccess, WindowsChildSessionCredentials, CancellationToken, Task<IStartupProfile>> _open;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Font _title, _caption;
    private readonly ToolTip _hints;
    private readonly SettingsList _fields = new(), _actions = new();
    private readonly TextBox _password = new() { BorderStyle = BorderStyle.None };
    private readonly SettingsCaption _state, _hint;
    private readonly SettingsActionRow _load, _changePassword;
    private readonly SettingsList _automatic = new();
    private readonly SettingsSwitch _onOpen;
    private readonly AccountConnectionPreferences? _preferences;
    private readonly HashSet<string> _paused;
    private readonly StartupBulkActions _bulk;
    private readonly TableLayoutPanel _content;
    private StartupAppList? _rows;
    private IStartupProfile? _profile;
    private int _revision;
    private bool _saved, _rejected, _waitingForSaved, _usedSaved, _hasSnapshot, _manual;
    internal bool Busy { get; private set; }

    /// <summary>创建页面本身不访问密码。首次手动加载成功后，可选择下次点页签时使用该账户的保存项。</summary>
    internal IndependentStartupPage(StartupProfileAccess target, Font title, Font caption, ToolTip hints,
        bool saved, Action requireCurrent, Func<WindowsChildSessionCredentials?> readSaved,
        Func<StartupProfileAccess, WindowsChildSessionCredentials, CancellationToken, Task<IStartupProfile>> open,
        AccountConnectionPreferences? preferences = null, HashSet<string>? paused = null)
    {
        _target = target;
        _title = title;
        _caption = caption;
        _hints = hints;
        _saved = saved;
        _requireCurrent = requireCurrent;
        _readSaved = readSaved;
        _open = open;
        _preferences = preferences;
        _paused = paused ?? [];
        _content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _content.SuspendLayout();
        _hint = SettingsCaption.Footnote(UiText.IndependentStartupHint, caption);
        _content.Controls.Add(_hint);
        _fields.AddRow(new SettingsInputRow(UiText.AccountPassword, _password, title,
            new PasswordVisibilityButton(_password), stacked: true));
        _content.Controls.Add(_fields);
        _load = new SettingsActionRow(UiText.IndependentStartupLoad, title,
            async (_, _) => await RunAsync(StartupProfileAction.Scan));
        _actions.AddRow(_load);
        _changePassword = new SettingsActionRow(UiText.StartupUseOnce, title, (_, _) =>
        {
            _waitingForSaved = false;
            _manual = !_manual;
            if (!_manual) { _password.Clear(); _password.ClearUndo(); }
            RefreshActions();
            if (_manual) _password.Focus();
        });
        _actions.AddRow(_changePassword);
        _content.Controls.Add(_actions);
        _onOpen = new SettingsSwitch(UiText.LoadStartupOnOpen, title);
        _onOpen.CheckedChanged += SaveAutomatic;
        _automatic.AddRow(_onOpen);
        _content.Controls.Add(_automatic);
        _state = SettingsCaption.Footnote("", caption);
        _content.Controls.Add(_state);
        _bulk = new StartupBulkActions(title, batch => ChangeAsync(batch), () => RunAsync(StartupProfileAction.Restore));
        _content.Controls.Add(_bulk.View);
        _password.TextChanged += (_, _) =>
        {
            _waitingForSaved = false;
            if (_password.TextLength > 0) _manual = true;
            RefreshActions();
        };
        _password.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            _load.PerformClick();
        };
        RefreshActions();
        _content.ResumeLayout(false);
        SetPageContent(_content);
    }

    /// <summary>只消费一次主动点页签的意图。切页、输过临时密码和上次验证未完成时都不代为验证。</summary>
    internal void OnTabOpened()
    {
        if (IsDisposed || Disposing || Busy || _profile != null || _manual ||
            _preferences?.Profile.LoadStartupOnOpen != true || _paused.Contains(_target.Account.Sid)) return;
        _waitingForSaved = true;
        UpdateSaved(_target.Account, _saved);
    }

    /// <summary>首屏后台查询可能晚于打开启动项页；失败后不再用迟到的保存标记覆盖重填提示。</summary>
    internal void UpdateSaved(LoginAccount account, bool saved)
    {
        if (account != _target.Account || _rejected || Busy || _profile != null || IsDisposed || Disposing) return;
        _saved = saved;
        RefreshActions();
        if (_waitingForSaved && saved && !_manual && _onOpen.Checked && Visible)
            _ = RunAsync(StartupProfileAction.Scan);
    }

    /// <summary>本次输入的密码不会启用自动加载，关闭开关后迟到的保存项查询也不再触发。</summary>
    private void SaveAutomatic(object? sender, EventArgs args)
    {
        _waitingForSaved = false;
        if (_preferences == null || Busy || _onOpen.Checked && !(_usedSaved && _hasSnapshot)) return;
        if (!_preferences.SaveStartupLoad(_onOpen.Checked)) _state.Text = UiText.ScanSaveError;
        RefreshActions();
    }

    /// <summary>加载前和加载后共用一个操作行。扫描和批量操作只复用已打开的通道，不能隐式再次验证。</summary>
    private void RefreshActions()
    {
        bool loaded = _profile != null;
        bool useSaved = _saved && !_manual;
        _hint.Text = loaded ? UiText.IndependentStartupScope : useSaved ? UiText.IndependentStartupSaved : UiText.IndependentStartupHint;
        _fields.Visible = !loaded && !useSaved;
        _fields.Enabled = !Busy;
        _password.PlaceholderText = UiText.IndependentStartupPassword;
        _load.Text = loaded ? UiText.ScanNow : UiText.IndependentStartupLoad;
        _load.Enabled = !Busy && (loaded || useSaved || _password.TextLength > 0);
        _changePassword.Visible = !loaded && _saved;
        _changePassword.Enabled = !Busy;
        _changePassword.Text = _manual ? UiText.StartupUseSaved : UiText.StartupUseOnce;
        _onOpen.CheckedChanged -= SaveAutomatic;
        _onOpen.Checked = _preferences?.Profile.LoadStartupOnOpen == true;
        _onOpen.CheckedChanged += SaveAutomatic;
        _automatic.Visible = _onOpen.Checked || _preferences != null && _hasSnapshot && _usedSaved;
        _onOpen.Enabled = !Busy;
        _bulk.View.Visible = loaded;
        if (Busy || !loaded) _bulk.Suspend();
        if (_rows != null) _rows.Enabled = !Busy;
    }

    /// <summary>用户点开关后仅提交最近一次回读的行号，不发送名称、注册表键名或程序路径。</summary>
    private Task ChangeAsync(StartupRuleBatch batch, bool single = false) =>
        batch.Candidates.Length == 0 ? Task.CompletedTask :
        RunAsync(batch.Allowed ? StartupProfileAction.Enable : StartupProfileAction.Disable, batch, single);

    /// <summary>独立账户永远不回退到主桌面的旧凭据。保存项不可用时只提示本次输入，不自动重试。</summary>
    private WindowsChildSessionCredentials Credentials()
    {
        if (_manual || !_saved)
        {
            if (_password.TextLength == 0) throw new InvalidOperationException(UiText.EnterPassword);
            return CredentialInputDialog.ReadFields(_target.Account.Name, _target.Account.Domain, _password);
        }
        try { return _readSaved() ?? throw new InvalidOperationException(UiText.StartupPasswordUnavailable); }
        catch (InvalidDataException ex) { throw new InvalidOperationException(UiText.StartupPasswordUnavailable, ex); }
    }

    /// <summary>所有系统访问都在后台。用户切页、换账户或校验失败时，不把迟到的扫描结果带到新页面。</summary>
    private async Task RunAsync(StartupProfileAction action, StartupRuleBatch? batch = null, bool single = false)
    {
        if (Busy || IsDisposed || Disposing || _profile == null && action != StartupProfileAction.Scan) return;
        _waitingForSaved = false;
        var token = _lifetime.Token;
        Busy = true;
        RefreshActions();
        _state.Text = action switch
        {
            StartupProfileAction.Scan => UiText.Scanning,
            StartupProfileAction.Restore => UiText.RestoringStartupApps,
            _ => string.Format(UiText.ProcessingStartup, batch!.Candidates.Length)
        };
        try
        {
            _requireCurrent();
            if (_profile == null)
            {
                _usedSaved = _saved && !_manual;
                if (_usedSaved) _paused.Add(_target.Account.Sid);
                using var credentials = Credentials();
                var opened = await Task.Run(() => _open(_target, credentials, token), token);
                if (token.IsCancellationRequested) { opened.Dispose(); return; }
                _profile = opened;
                _requireCurrent();
                if (_usedSaved) _paused.Remove(_target.Account.Sid);
            }
            var request = new StartupProfileCommand(action, _revision, batch?.Candidates.Select(entry =>
                int.Parse(entry.Fingerprint!, System.Globalization.CultureInfo.InvariantCulture)).ToArray() ?? []);
            var profile = _profile;
            var result = await Task.Run(() => profile.SendAsync(request, token), token);
            if (token.IsCancellationRequested) return;
            _requireCurrent();
            var entries = result.Entries(request);
            _revision = result.Revision;
            _hasSnapshot = result.Items != null;
            string notice = action switch
            {
                StartupProfileAction.Scan => entries.Length == 0 && result.Items != null ? UiText.NoEditableItems : "",
                StartupProfileAction.Restore => result.Failed == 0 ? UiText.StartupAppsRestored : UiText.IndependentStartupRestoreFailed,
                _ when single => result.Changed == 1 ? string.Format(UiText.Detail, batch!.Candidates[0].Name,
                    batch.Allowed ? UiText.EntryRestored : UiText.SkipNext) : UiText.EntryChanged,
                _ => string.Format(UiText.BatchSummary, batch!.Allowed ? UiText.EnableAll : UiText.DisableAll,
                    result.Changed, batch.Skipped, result.Failed)
            };
            _state.Text = result.Items != null ? notice : (notice.Length > 0 ? notice + Environment.NewLine : "") + UiText.ScanRetry;
            if (result.Items != null && result.Incomplete)
                _state.Text += (_state.Text.Length == 0 ? "" : Environment.NewLine) + UiText.IncompleteScan;
            Render(entries);
        }
        catch (Exception error) when (StartupProfilePipe.Failed(error))
        {
            if (token.IsCancellationRequested) return;
            bool stopAutomatic = _profile == null && _usedSaved && _preferences?.Profile.LoadStartupOnOpen == true;
            if (_profile == null) { _saved = false; _rejected = true; }
            _profile?.Dispose();
            _profile = null;
            _hasSnapshot = false;
            _revision = 0;
            _rows?.Dispose();
            _rows = null;
            _state.Text = error is InvalidOperationException or ArgumentException ? error.Message : UiText.IndependentStartupRetry;
            if (stopAutomatic)
                _state.Text += Environment.NewLine + (_preferences!.SaveStartupLoad(false) ? UiText.StartupAutoStopped : UiText.ScanSaveError);
        }
        finally
        {
            Busy = false;
            if (!token.IsCancellationRequested) RefreshActions();
        }
    }

    /// <summary>复用主桌面的开关、批量确认和滚动位置。每一行仅绑定本页的快照。</summary>
    private void Render(StartupEntry[] entries)
    {
        if (_rows == null)
        {
            _rows = new StartupAppList(this, _title, _caption, _hints,
                async row => await ChangeAsync(new StartupRuleBatch([row.Entry], row.Entry.Blocked), single: true));
            _content.Controls.Add(_rows);
        }
        var profile = _profile!;
        int revision = _revision;
        var token = _lifetime.Token;
        _rows.Render(entries.Length > 0 ? entries : null, async index =>
        {
            if (token.IsCancellationRequested || profile != _profile || revision != _revision) return null;
            try
            {
                var pixels = await profile.IconAsync(revision, index, token);
                return !token.IsCancellationRequested && profile == _profile && revision == _revision
                    ? StartupIcon.FromPixels(pixels) : null;
            }
            catch (Exception error) when (StartupProfilePipe.Failed(error) || StartupIcon.Unavailable(error)) { return null; }
        });
        _bulk.Update(entries);
    }

    /// <summary>离开页面立即关闭本次访问，清除密码草稿和编辑器撤销缓冲。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_lifetime.IsCancellationRequested)
        {
            _lifetime.Cancel();
            _profile?.Dispose();
            _password.Clear();
            _password.ClearUndo();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
