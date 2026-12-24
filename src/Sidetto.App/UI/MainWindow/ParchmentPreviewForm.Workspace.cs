// 文件职责：设置抽屉的共享工作区入口/子页、目录选择、权限弹窗、迁移编排与拖入处理。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly ISharedWorkspaceService _sharedWorkspace;
    private SettingsActionRow? _workspaceRow;
    private PaperScrollPage? _workspacePage;
    private WorkspaceDropBox? _workspaceDropBox;
    private SettingsCaption? _workspacePathLabel, _workspaceStatus;
    private SettingsActionRow? _workspaceOpenRow, _workspaceChangeRow, _workspaceGrantRow;
    private bool _workspaceBusy;

    private ISharedWorkspaceService CreateDefaultWorkspaceService()
    {
        var platform = new WindowsWorkspacePlatform();
        var security = new WindowsWorkspaceSecurity();
        var config = new WorkspaceConfigStore(platform, security,
            new WorkspaceGate(WorkspaceGate.DefaultMutexName, AppendWorkspaceLog), AppendWorkspaceLog);
        var access = new WorkspaceAccessService(platform, security,
            CaptureWorkspaceAccounts, AppendWorkspaceLog);
        var engine = new WorkspaceTransferEngine(platform, new WindowsFileLockInspector(),
            AppendWorkspaceLog,
            journalRootProvider: () => WorkspacePaths.TransactionsDirectory(config.PublicRoot),
            publicRootProvider: () => config.PublicRoot);
        return new SharedWorkspaceService(platform, config, access, engine, new WindowsWorkspaceFolderOpener(),
            AppendWorkspaceLog);
    }

    /// <summary>服务在后台线程记录日志时切回 UI 线程，避免活动日志控件被跨线程访问。</summary>
    private void AppendWorkspaceLog(string message, LogLevel level)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                try { BeginInvoke(new Action(() => AppendLog(message, level))); }
                catch (InvalidOperationException) { /* 窗口正在关闭时忽略后台日志更新。 */ }
            }
            return;
        }
        AppendLog(message, level);
    }

    /// <summary>账户快照来自 Windows 会话和账户状态，必须在 UI 线程读取后再交给后台权限检查。</summary>
    private WorkspaceAccountSnapshot CaptureWorkspaceAccounts()
    {
        if (!InvokeRequired)
        {
            ReadAccounts();
            return WorkspaceAccountSnapshot.Capture(_accounts);
        }
        if (!IsHandleCreated || IsDisposed || Disposing) return WorkspaceAccountSnapshot.Capture(_accounts);
        return (WorkspaceAccountSnapshot)Invoke(new Func<WorkspaceAccountSnapshot>(() =>
        {
            ReadAccounts();
            return WorkspaceAccountSnapshot.Capture(_accounts);
        }));
    }

    private async void OpenWorkspacePage(object? sender, EventArgs e)
    {
        try { await OpenWorkspacePageAsync(); }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.Workspace, ex); }
    }

    internal async Task OpenWorkspacePageAsync()
    {
        if (_workspaceRow == null) return;
        var page = BuildWorkspacePage();
        ShowDrawerPage(_workspaceRow, page);
        _workspacePage = page;
        await RefreshWorkspaceAsync();
    }

    private PaperScrollPage BuildWorkspacePage()
    {
        var page = new PaperScrollPage();
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.SetPageContent(content);

        content.Controls.Add(SectionHeading(UiText.WorkspaceCurrentPath, compact: true));
        _workspacePathLabel = SettingsCaption.Footnote(_sharedWorkspace.Current?.CurrentPath ?? UiText.WorkspaceLoading, _labelFont);
        _workspacePathLabel.AccessibleName = UiText.WorkspaceCurrentPath;
        content.Controls.Add(_workspacePathLabel);
        _workspaceStatus = SettingsCaption.Footnote(UiText.WorkspaceLoading, _labelFont);
        content.Controls.Add(_workspaceStatus);

        _workspaceDropBox = new WorkspaceDropBox(_sectionFont, _labelFont)
        {
            AccessibleName = UiText.WorkspaceDropBoxTitle,
            AccessibleDescription = UiText.WorkspaceDropBoxHint,
            Dock = DockStyle.Top,
        };
        DrawerMetrics.Margin(_workspaceDropBox, 14, 6, 14, 10);
        _workspaceDropBox.FilesDropped += OnWorkspaceDropBoxFilesDropped;
        _workspaceDropBox.SetBusy(true);
        content.Controls.Add(_workspaceDropBox);

        var actions = new SettingsList(topGap: 8);
        _workspaceOpenRow = new SettingsActionRow(UiText.WorkspaceOpenFolder, _bodyFont, (_, _) => OpenWorkspaceFolder(), false)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Enabled = false,
        };
        _workspaceChangeRow = new SettingsActionRow(UiText.WorkspaceChangeLocation, _bodyFont,
            async (_, _) => await ChangeWorkspaceLocationAsync(), true)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Enabled = false,
        };
        _workspaceGrantRow = new SettingsActionRow(UiText.WorkspaceGrantAccess, _bodyFont,
            async (_, _) => await GrantWorkspaceAccessAsync(), false)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Visible = false,
        };
        actions.AddRow(_workspaceOpenRow);
        actions.AddRow(_workspaceChangeRow);
        actions.AddRow(_workspaceGrantRow);
        content.Controls.Add(actions);
        return page;
    }

    internal async Task RefreshWorkspaceAsync()
    {
        if (_workspaceBusy) return;
        _workspaceBusy = true;
        UpdateWorkspaceActions();
        try
        {
            var token = _updateLifetime.Token;
            var location = await _sharedWorkspace.LoadAsync(token);
            UpdateWorkspaceRow(location);
            if (!IsWorkspacePageActive()) return;
            SetWorkspacePagePath(location.CurrentPath);
            _workspaceStatus!.Text = UiText.WorkspaceLoading;
            var report = await _sharedWorkspace.CheckAccessAsync(location.CurrentPath, token);
            if (IsWorkspacePageActive() && _sharedWorkspace.Current is { } latest)
                PresentWorkspaceStatus(latest, report);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            AppendLog(string.Format(UiText.WorkspaceMoveFailedLog, UiText.Workspace, ex.Message), LogLevel.Warning);
            if (IsWorkspacePageActive() && _workspaceStatus != null)
                _workspaceStatus.Text = UiText.WorkspaceStatusUnavailable + " " + ex.Message;
        }
        finally
        {
            _workspaceBusy = false;
            UpdateWorkspaceActions();
        }
    }

    private void UpdateWorkspaceRow(WorkspaceLocation location)
    {
        if (_workspaceRow is not { IsDisposed: false }) return;
        _workspaceRow.AccessibleDescription = location.CurrentPath;
        _commandHints.SetToolTip(_workspaceRow, location.CurrentPath);
    }

    private bool IsWorkspacePageActive() =>
        _workspacePage is { IsDisposed: false } && ReferenceEquals(_drawerChild, _workspacePage);

    private void PresentWorkspaceStatus(WorkspaceLocation location, WorkspaceAccessReport report)
    {
        if (!IsWorkspacePageActive()) return;
        SetWorkspacePagePath(location.CurrentPath);
        if (_workspaceStatus!.IsDisposed) return;
        if (report.Error != null)
        {
            _workspaceStatus.Text = report.Error;
            if (_workspaceGrantRow is { IsDisposed: false } errorGrant) errorGrant.Visible = false;
            return;
        }
        if (report.AllAllowed)
        {
            _workspaceStatus.Text = UiText.WorkspaceStatusOk;
            if (_workspaceGrantRow is { IsDisposed: false } okGrant) okGrant.Visible = false;
            return;
        }
        string missing = WorkspaceAccessService.ReportMissing(report);
        _workspaceStatus.Text = missing + (_administrator == true ? "" : Environment.NewLine + UiText.WorkspaceGrantAdminRequired);
        if (_workspaceGrantRow is { IsDisposed: false } grant)
        {
            grant.Visible = true;
            grant.Enabled = _administrator == true && !_workspaceBusy;
        }
    }

    private void SetWorkspacePagePath(string path)
    {
        if (_workspacePathLabel is { IsDisposed: false })
        {
            _workspacePathLabel.Text = path;
            _workspacePathLabel.AccessibleDescription = path;
        }
        if (_workspaceOpenRow is { IsDisposed: false } openRow) openRow.Enabled = !_workspaceBusy;
        if (_workspaceChangeRow is { IsDisposed: false } changeRow) changeRow.Enabled = !_workspaceBusy;
    }

    private void UpdateWorkspaceActions()
    {
        bool active = _sharedWorkspace.Current != null && !_workspaceBusy;
        if (_workspaceOpenRow is { IsDisposed: false } openRow) openRow.Enabled = active;
        if (_workspaceChangeRow is { IsDisposed: false } changeRow) changeRow.Enabled = active;
        if (_workspaceGrantRow is { IsDisposed: false, Visible: true } grantRow) grantRow.Enabled = _administrator == true && !_workspaceBusy;
        if (_workspaceDropBox is { IsDisposed: false } dropBox) dropBox.SetBusy(_workspaceBusy);
    }

    private void OpenWorkspaceFolder()
    {
        try
        {
            if (_sharedWorkspace.Current == null)
            {
                _ = OpenWorkspaceFolderAsync();
                return;
            }
            _sharedWorkspace.OpenCurrentFolder();
        }
        catch (Exception ex) when (IsDisplayable(ex))
        { ShowError(UiText.WorkspaceOpenFolder, ex); }
    }

    private async Task OpenWorkspaceFolderAsync()
    {
        try
        {
            await RefreshWorkspaceAsync();
            if (_sharedWorkspace.Current != null) _sharedWorkspace.OpenCurrentFolder();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.WorkspaceOpenFolder, ex); }
    }

    private string? PickWorkspaceFolder(string current)
    {
        using var picker = new FolderBrowserDialog
        {
            Description = UiText.WorkspaceChangeLocation,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(current) ? current : "",
        };
        return picker.ShowDialog(this) == DialogResult.OK ? picker.SelectedPath : null;
    }

    private async Task ChangeWorkspaceLocationAsync()
    {
        if (_workspaceBusy) return;
        try
        {
            if (_sharedWorkspace.Current == null) await RefreshWorkspaceAsync();
            if (_sharedWorkspace.Current is not { } location) return;
            if (_administrator != true)
            {
                PaperDialog.Tell(this, UiText.WorkspaceChangeLocation, UiText.WorkspaceAdminRequired, error: true);
                return;
            }
            string? picked = PickWorkspaceFolder(location.CurrentPath);
            if (string.IsNullOrWhiteSpace(picked)) return;
            var validation = WorkspacePaths.ValidateSwitchTarget(location.CurrentPath, picked);
            string? pathError = validation switch
            {
                WorkspacePathValidation.Valid => null,
                WorkspacePathValidation.SameAsCurrent => UiText.WorkspaceTargetSame,
                WorkspacePathValidation.InsideCurrent => UiText.WorkspaceTargetInside,
                WorkspacePathValidation.ContainsCurrent => UiText.WorkspaceTargetContains,
                _ => UiText.WorkspacePathUnsupported,
            };
            if (pathError != null)
            {
                PaperDialog.Tell(this, UiText.WorkspaceChangeLocation, pathError, error: true);
                return;
            }
            string target = WorkspacePaths.Normalize(picked);
            if (WorkspacePaths.ContainsFixedPublicRoot(target, _sharedWorkspace.PublicRoot) &&
                !WorkspacePaths.EqualsPath(target, _sharedWorkspace.PublicRoot))
            {
                PaperDialog.Tell(this, UiText.WorkspaceChangeLocation, UiText.WorkspaceTargetContainsFixedRoot, error: true);
                return;
            }

            WorkspaceAccessReport report;
            while (true)
            {
                _workspaceBusy = true;
                try { report = await _sharedWorkspace.CheckAccessAsync(target); }
                finally { _workspaceBusy = false; }
                if (report.AllAllowed) break;
                if (report.Error != null)
                {
                    PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, report.Error, error: true);
                    return;
                }
                bool canGrant = _administrator == true;
                using var permission = new WorkspacePermissionDialog(target, report.Missing, canGrant);
                if (permission.ShowDialog(this) != DialogResult.OK || !canGrant) return;
                var grant = await _sharedWorkspace.GrantAccessAsync(target);
                if (!grant.Succeeded)
                {
                    PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, grant.Error ?? UiText.WorkspaceGrantFailed, error: true);
                    return;
                }
                AppendLog(UiText.WorkspaceGrantSuccess);
            }

            using var move = new WorkspaceMoveDialog(location.CurrentPath, target);
            move.ShowDialog(this);
            switch (move.Choice)
            {
                case WorkspaceMoveChoice.SwitchOnly:
                    await ExecuteSwitchWithoutMigrationAsync(target);
                    return;
                case WorkspaceMoveChoice.Migrate:
                    await ExecuteSwitchWithMigrationAsync(location, target, move.TransferFiles, move.KeepOriginal);
                    return;
            }
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.WorkspaceChangeLocation, ex);
        }
    }

    private async Task ExecuteSwitchWithoutMigrationAsync(string target)
    {
        try
        {
            _workspaceBusy = true;
            var result = await _sharedWorkspace.SwitchWithoutMigrationAsync(target);
            if (result.Succeeded)
            {
                await RefreshWorkspaceAsync();
                return;
            }
            PaperDialog.Tell(this, UiText.WorkspaceMoveTitle, result.Error ?? UiText.WorkspaceStatusUnavailable, error: true);
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.WorkspaceMoveTitle, ex); }
        finally
        {
            _workspaceBusy = false;
            UpdateWorkspaceActions();
        }
    }

    private async Task ExecuteSwitchWithMigrationAsync(WorkspaceLocation location, string target,
        bool transferFiles, bool keepOriginal)
    {
        WorkspaceConflictChoice conflictChoice = WorkspaceConflictChoice.Skip;
        while (true)
        {
            WorkspaceSwitchPlan plan;
            _workspaceBusy = true;
            try { plan = await _sharedWorkspace.PlanSwitchAsync(target, transferFiles, keepOriginal); }
            finally { _workspaceBusy = false; }
            if (plan.Error != null)
            {
                switch (AskSwitchFailure(plan.Error, allowRetry: false))
                {
                    case WorkspaceFailureAction.SwitchOnly:
                        await ExecuteSwitchWithoutMigrationAsync(target);
                        break;
                }
                return;
            }
            if (plan.HasConflicts)
            {
                using var conflict = new WorkspaceConflictDialog(plan.Conflicts);
                if (conflict.ShowDialog(this) != DialogResult.OK) return;
                conflictChoice = conflict.SelectedChoice;
            }
            if (plan.BlockedByLocks)
            {
                using var locked = new WorkspaceLockedDialog(plan.LockedFiles);
                locked.ShowDialog(this);
                if (locked.Choice == WorkspaceLockedChoice.Retry) continue;
                if (locked.Choice == WorkspaceLockedChoice.SwitchOnly)
                    await ExecuteSwitchWithoutMigrationAsync(target);
                return;
            }

            WorkspaceSwitchResult? result = null;
            try
            {
                using var progress = new WorkspaceProgressDialog();
                progress.ShowProgress(this, async (reporter, ct) =>
                {
                    result = await _sharedWorkspace.SwitchAsync(
                        new WorkspaceSwitchRequest(location, target, transferFiles, keepOriginal, conflictChoice),
                        reporter, ct);
                });
            }
            catch (Exception ex) when (IsDisplayable(ex))
            {
                ShowError(UiText.WorkspaceMoveTitle, ex);
                return;
            }
            if (result == null) return;
            if (result.Succeeded)
            {
                await RefreshWorkspaceAsync();
                return;
            }
            if (result.LockedFiles.Count > 0)
            {
                using var locked = new WorkspaceLockedDialog(result.LockedFiles.Select(path =>
                    new WorkspaceLockedFile(path, [])).ToArray());
                locked.ShowDialog(this);
                if (locked.Choice == WorkspaceLockedChoice.Retry) continue;
                if (locked.Choice == WorkspaceLockedChoice.SwitchOnly)
                    await ExecuteSwitchWithoutMigrationAsync(target);
                return;
            }
            if (result.Outcome == WorkspaceTransferOutcome.Canceled)
            {
                PaperDialog.Tell(this, UiText.WorkspaceMoveTitle, result.Error ?? UiText.WorkspaceMoveCanceledRolledBack);
                return;
            }
            switch (AskSwitchFailure(result.Error ?? UiText.WorkspaceStatusUnavailable, allowRetry: true))
            {
                case WorkspaceFailureAction.Retry:
                    continue;
                case WorkspaceFailureAction.SwitchOnly:
                    await ExecuteSwitchWithoutMigrationAsync(target);
                    return;
                default:
                    return;
            }
        }
    }

    private enum WorkspaceFailureAction { Cancel, Retry, SwitchOnly }

    private WorkspaceFailureAction AskSwitchFailure(string message, bool allowRetry)
    {
        using var dialog = new PaperDialog(Program.DisplayName, UiText.WorkspaceMoveTitle, message, width: 460, error: true);
        if (allowRetry) dialog.AddAction(UiText.WorkspaceLockedRetry, DialogResult.OK, accent: true);
        dialog.AddAction(UiText.WorkspaceSwitchOnly, DialogResult.Yes);
        var cancel = dialog.AddAction(UiText.Cancel, DialogResult.Cancel);
        dialog.AcceptButton = dialog.CancelButton = cancel;
        dialog.ActiveControl = cancel;
        var result = dialog.ShowDialog(this);
        return result == DialogResult.OK ? WorkspaceFailureAction.Retry
            : result == DialogResult.Yes ? WorkspaceFailureAction.SwitchOnly : WorkspaceFailureAction.Cancel;
    }

    private async Task GrantWorkspaceAccessAsync()
    {
        if (_sharedWorkspace.Current is not { } location) return;
        if (_administrator != true)
        {
            PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, UiText.WorkspaceAdminRequired, error: true);
            return;
        }
        try
        {
            _workspaceBusy = true;
            var grant = await _sharedWorkspace.GrantAccessAsync(location.CurrentPath);
            if (!grant.Succeeded)
            {
                PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, grant.Error ?? UiText.WorkspaceGrantFailed, error: true);
                return;
            }
            AppendLog(UiText.WorkspaceGrantSuccess);
            _workspaceBusy = false;
            await RefreshWorkspaceAsync();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.WorkspacePermissionTitle, ex); }
        finally
        {
            _workspaceBusy = false;
            UpdateWorkspaceActions();
        }
    }

    private void OnWorkspaceDropBoxFilesDropped(IReadOnlyList<string> paths) => _ = HandleWorkspaceDropAsync(paths);

    private async Task HandleWorkspaceDropAsync(IReadOnlyList<string> paths)
    {
        if (IsDisposed || Disposing || _workspaceBusy) return;
        try
        {
            _workspaceBusy = true;
            UpdateWorkspaceActions();
            if (_sharedWorkspace.Current == null) await _sharedWorkspace.LoadAsync(_updateLifetime.Token);
            var plan = await _sharedWorkspace.PlanDropAsync(paths, _updateLifetime.Token);
            if (plan.Selection.Ignored)
            {
                AppendLog(UiText.WorkspaceDropIgnored, LogLevel.Info);
                return;
            }
            if (plan.Error != null)
            {
                AppendLog(string.Format(UiText.WorkspaceMoveFailedLog, UiText.Workspace, plan.Error), LogLevel.Warning);
                PaperDialog.Tell(this, UiText.Workspace, plan.Error, error: true);
                return;
            }
            WorkspaceConflictChoice choice = WorkspaceConflictChoice.Skip;
            if (plan.HasConflicts)
            {
                using var conflict = new WorkspaceConflictDialog(plan.Conflicts);
                if (conflict.ShowDialog(this) != DialogResult.OK) return;
                choice = conflict.SelectedChoice;
            }
            if (plan.BlockedByLocks)
            {
                using var locked = new WorkspaceLockedDialog(plan.LockedFiles, allowSwitchOnly: false);
                locked.ShowDialog(this);
                if (locked.Choice != WorkspaceLockedChoice.Retry) return;
                _workspaceBusy = false;
                await HandleWorkspaceDropAsync(paths);
                return;
            }
            WorkspaceDropResult? result = null;
            try
            {
                using var progress = new WorkspaceProgressDialog();
                progress.ShowProgress(this, async (reporter, ct) =>
                {
                    result = await _sharedWorkspace.ImportDroppedAsync(paths, choice, reporter, ct);
                });
            }
            catch (Exception ex) when (IsDisplayable(ex))
            {
                ShowError(UiText.Workspace, ex);
                return;
            }
            if (result == null) return;
            if (result.Ignored)
            {
                AppendLog(UiText.WorkspaceDropIgnored, LogLevel.Info);
                return;
            }
            if (result.Succeeded)
            {
                if (IsWorkspacePageActive() || _workspacePage != null) await RefreshWorkspaceAsync();
                return;
            }
            if (result.Outcome == WorkspaceTransferOutcome.Canceled)
            {
                PaperDialog.Tell(this, UiText.Workspace, result.Error ?? UiText.WorkspaceMoveCanceledRolledBack);
                return;
            }
            PaperDialog.Tell(this, UiText.Workspace, result.Error ?? UiText.WorkspaceStatusUnavailable, error: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.Workspace, ex); }
        finally
        {
            _workspaceBusy = false;
            UpdateWorkspaceActions();
        }
    }

    private async void SyncWorkspaceAfterAccountCreated(LoginAccount account)
    {
        try
        {
            var result = await _sharedWorkspace.SyncAfterAccountCreatedAsync(account);
            if (!result.Succeeded && result.Error != null)
            {
                AppendLog(string.Format(UiText.WorkspaceAccessSyncWarning, result.Error), LogLevel.Warning);
                if (!IsDisposed && !Disposing)
                    PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, result.Error, error: true);
            }
            if (_sharedWorkspace.Current != null && IsWorkspacePageActive())
            {
                var report = await _sharedWorkspace.RefreshAfterAccountChangedAsync();
                PresentWorkspaceStatus(_sharedWorkspace.Current, report);
            }
        }
        catch (Exception ex) when (IsDisplayable(ex))
        { AppendLog(string.Format(UiText.WorkspaceAccessSyncWarning, ex.Message), LogLevel.Warning); }
    }

    private async void RefreshWorkspaceAfterAccountChanged()
    {
        try
        {
            var report = await _sharedWorkspace.RefreshAfterAccountChangedAsync();
            if (_sharedWorkspace.Current is { } location && IsWorkspacePageActive())
                PresentWorkspaceStatus(location, report);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        { AppendLog(string.Format(UiText.WorkspaceAccessSyncWarning, ex.Message), LogLevel.Warning); }
    }

    private async void RemoveWorkspaceAccount(string sid)
    {
        try { await _sharedWorkspace.RemoveAccountAsync(sid); }
        catch (Exception ex) when (IsDisplayable(ex))
        { AppendLog(string.Format(UiText.WorkspaceAclCleanupFailed, sid, ex.Message), LogLevel.Warning); }
    }
}
