// 文件职责：为账户首页和原设置侧栏提供共享工作区页面，处理目录选择、访问授权、迁移和文件拖入。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly ISharedWorkspaceService _sharedWorkspace;
    private Button? _workspaceRow;
    private PaperScrollPage? _workspacePage;
    private WorkspaceImportControls? _workspaceImport;
    private SettingsCaption? _workspacePathLabel, _workspaceStatus;
    private SettingsActionRow? _workspaceOpenRow, _workspaceChangeRow, _workspaceGrantRow;
    private bool _workspaceBusy;
    private bool _workspaceRefreshRequested;

    /// <summary>组装本机工作区服务，接入账户核验、目录权限、文件迁移和活动日志。</summary>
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
            publicRootProvider: () => config.PublicRoot,
            personalJournalRoot: Path.Combine(UserDataMigration.Root, "WorkspaceTransactions"));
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

    /// <summary>用独立副本核对 Windows 会话和账户，不等待窗口线程，也不改动首页的当前选择。</summary>
    private WorkspaceAccountSnapshot CaptureWorkspaceAccounts() =>
        WorkspaceAccountSnapshot.Capture(_accounts.Inspect(_sessionInspector).Accounts);

    /// <summary>响应工作区入口点击，打开失败时在当前窗口说明原因。</summary>
    private async void OpenWorkspacePage(object? sender, EventArgs e)
    {
        try { await OpenWorkspacePageAsync(); }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.Workspace, ex); }
    }

    /// <summary>在当前布局中打开共享工作区，并读取目录和各账户的访问状态。</summary>
    internal async Task OpenWorkspacePageAsync()
    {
        if (_workspaceRow == null) return;
        var page = BuildWorkspacePage();
        ShowDrawerPage(_workspaceRow, page);
        _workspacePage = page;
        await RefreshWorkspaceAsync();
    }

    /// <summary>创建包含目录状态、文件拖入区和管理操作的滚动页。</summary>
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

        _workspaceImport = new WorkspaceImportControls(content, _sectionFont, _labelFont, _bodyFont, _previewPreferences, _showError);
        _workspaceImport.Selected += OnWorkspaceFilesSelected;

        var actions = new SettingsList(topGap: 8);
        _workspaceOpenRow = new SettingsActionRow(UiText.WorkspaceOpenFolder, _bodyFont, (_, _) => OpenWorkspaceFolder(), false)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Enabled = false,
        };
        _workspaceChangeRow = new SettingsActionRow(UiText.WorkspaceChangeLocation, _bodyFont,
            async (_, _) => await ChangeWorkspaceLocationAsync(PickWorkspaceFolder), true)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Enabled = false,
        };
        _workspaceGrantRow = new SettingsActionRow(UiText.WorkspaceGrantAccess, _bodyFont,
            async (_, _) => await RunWorkspaceActionAsync(GrantWorkspaceAccessAsync), false)
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Visible = false,
        };
        actions.AddRow(_workspaceOpenRow);
        actions.AddRow(_workspaceChangeRow);
        actions.AddRow(_workspaceGrantRow);
        content.Controls.Add(actions);
        return page;
    }

    /// <summary>工作区操作期间重新打开页面时合并刷新请求，操作收尾后读取实际位置。</summary>
    internal Task RefreshWorkspaceAsync()
    {
        _workspaceRefreshRequested = true;
        return RunWorkspaceActionAsync();
    }

    /// <summary>切换、授权、导入共用忙碌状态，等新目录和权限都已显示才重新启用操作。</summary>
    private async Task RunWorkspaceActionAsync(Func<Task>? action = null)
    {
        if (_workspaceBusy || IsDisposed || Disposing) return;
        _workspaceBusy = true;
        UpdateWorkspaceActions();
        var original = _sharedWorkspace.Current;
        try
        {
            if (action != null) await action();
            if (original != _sharedWorkspace.Current) _workspaceRefreshRequested = true;
            while (_workspaceRefreshRequested && !IsDisposed && !Disposing)
            {
                _workspaceRefreshRequested = false;
                await RefreshWorkspaceCoreAsync();
            }
        }
        finally
        {
            _workspaceBusy = false;
            if (!IsDisposed && !Disposing) UpdateWorkspaceActions();
        }
    }

    /// <summary>重读工作区位置并更新入口提示，旧页面或旧目录的检查结果不能覆盖新页面。</summary>
    private async Task RefreshWorkspaceCoreAsync()
    {
        var token = _updateLifetime.Token;
        var page = _workspacePage;
        try
        {
            var location = await _sharedWorkspace.LoadAsync(token);
            if (token.IsCancellationRequested) return;
            UpdateWorkspaceRow(location);
            if (page != _workspacePage || !IsWorkspacePageActive()) return;
            SetWorkspacePagePath(location.CurrentPath);
            _workspaceStatus!.Text = UiText.WorkspaceLoading;
            var report = await _sharedWorkspace.CheckAccessAsync(location.CurrentPath, token);
            if (!token.IsCancellationRequested && page == _workspacePage && location == _sharedWorkspace.Current)
                PresentWorkspaceStatus(location, report);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            AppendLog(string.Format(UiText.WorkspaceMoveFailedLog, UiText.Workspace, ex.Message), LogLevel.Warning);
            if (page == _workspacePage && IsWorkspacePageActive() && _workspaceStatus != null)
                _workspaceStatus.Text = UiText.WorkspaceStatusUnavailable + " " + ex.Message;
        }
    }

    /// <summary>让入口的悬停提示和辅助功能说明都显示当前目录。</summary>
    private void UpdateWorkspaceRow(WorkspaceLocation location)
    {
        if (_workspaceRow is not { IsDisposed: false }) return;
        _workspaceRow.AccessibleDescription = location.CurrentPath;
        _commandHints.SetToolTip(_workspaceRow, location.CurrentPath);
    }

    /// <summary>检查工作区页是否仍是当前子页，避免异步结果写入已关闭的控件。</summary>
    private bool IsWorkspacePageActive() =>
        _workspacePage is { IsDisposed: false } && ReferenceEquals(_drawerChild, _workspacePage);

    /// <summary>显示访问检查结果，列出缺少权限的账户，并根据管理员权限启用授权操作。</summary>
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

    /// <summary>更新页面上的目录路径，并在空闲时允许打开或更改目录。</summary>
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

    /// <summary>按目录是否就绪、当前权限和任务状态更新操作按钮及拖入区。</summary>
    private void UpdateWorkspaceActions()
    {
        bool active = _sharedWorkspace.Current != null && !_workspaceBusy;
        if (_workspaceOpenRow is { IsDisposed: false } openRow) openRow.Enabled = active;
        if (_workspaceChangeRow is { IsDisposed: false } changeRow) changeRow.Enabled = active;
        if (_workspaceGrantRow is { IsDisposed: false, Visible: true } grantRow) grantRow.Enabled = _administrator == true && !_workspaceBusy;
        _workspaceImport?.SetBusy(!active);
    }

    /// <summary>打开当前工作区目录，尚未读取位置时先异步加载。</summary>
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

    /// <summary>刷新配置后打开已确认的工作区目录，失败时显示原因。</summary>
    private async Task OpenWorkspaceFolderAsync()
    {
        try
        {
            await RefreshWorkspaceAsync();
            if (_sharedWorkspace.Current != null) _sharedWorkspace.OpenCurrentFolder();
        }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.WorkspaceOpenFolder, ex); }
    }

    /// <summary>以现有目录为起点选择新位置，用户取消时返回空值。</summary>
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

    /// <summary>选择目录后统一处理切换和迁移，选择期间不接受其他工作区操作。</summary>
    internal Task ChangeWorkspaceLocationAsync(Func<string, string?> selectFolder) =>
        RunWorkspaceActionAsync(() => ChangeWorkspaceLocationCoreAsync(selectFolder));

    /// <summary>核对新目录及访问权限，再按用户的选择切换位置或同时迁移文件。</summary>
    private async Task ChangeWorkspaceLocationCoreAsync(Func<string, string?> selectFolder)
    {
        var page = _workspacePage;
        var lifetime = _updateLifetime.Token;
        try
        {
            if (!IsWorkspacePageActive() || _sharedWorkspace.Current is not { } location) return;
            if (_administrator != true)
            {
                PaperDialog.Tell(this, UiText.WorkspaceChangeLocation, UiText.WorkspaceAdminRequired, error: true);
                return;
            }
            string? picked = selectFolder(location.CurrentPath);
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

            while (true)
            {
                var report = await _sharedWorkspace.CheckAccessAsync(target, lifetime);
                if (lifetime.IsCancellationRequested || page != _workspacePage || !IsWorkspacePageActive() || location != _sharedWorkspace.Current) return;
                if (report.AllAllowed) break;
                if (report.Error != null)
                {
                    PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, report.Error, error: true);
                    return;
                }
                bool canGrant = _administrator == true;
                using var permission = new WorkspacePermissionDialog(report.TargetPath, report.Missing, canGrant);
                if (_showAccountDialog(permission) != DialogResult.OK || !canGrant || location != _sharedWorkspace.Current) return;
                var grant = await _sharedWorkspace.GrantAccessAsync(report, lifetime);
                if (lifetime.IsCancellationRequested || page != _workspacePage || !IsWorkspacePageActive() || location != _sharedWorkspace.Current) return;
                if (!grant.Succeeded)
                {
                    PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, grant.Error ?? UiText.WorkspaceGrantFailed, error: true);
                    return;
                }
                AppendLog(UiText.WorkspaceGrantSuccess);
            }

            using var move = new WorkspaceMoveDialog(location.CurrentPath, target);
            switch (_showAccountDialog(move))
            {
                case DialogResult.Yes:
                    await ExecuteSwitchWithoutMigrationAsync(target);
                    return;
                case DialogResult.OK:
                    await ExecuteSwitchWithMigrationAsync(location, target, move.TransferFiles, move.KeepOriginal);
                    return;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.WorkspaceChangeLocation, ex);
        }
    }

    /// <summary>只切换工作区目录，把原有文件留在原处。</summary>
    private async Task ExecuteSwitchWithoutMigrationAsync(string target)
    {
        var page = _workspacePage;
        var result = await _sharedWorkspace.SwitchWithoutMigrationAsync(target, _updateLifetime.Token);
        if (!result.Succeeded && page == _workspacePage && IsWorkspacePageActive())
            PaperDialog.Tell(this, UiText.WorkspaceMoveTitle, result.Error ?? UiText.WorkspaceStatusUnavailable, error: true);
    }

    /// <summary>检查文件冲突和占用情况，按用户选择执行迁移并显示进度。</summary>
    private async Task ExecuteSwitchWithMigrationAsync(WorkspaceLocation location, string target,
        bool transferFiles, bool keepOriginal)
    {
        var page = _workspacePage;
        while (true)
        {
            WorkspaceConflictChoice conflictChoice = WorkspaceConflictChoice.Skip;
            var plan = await _sharedWorkspace.PlanSwitchAsync(target, transferFiles, keepOriginal, _updateLifetime.Token);
            if (page != _workspacePage || !IsWorkspacePageActive() || location != _sharedWorkspace.Current) return;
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
                        new WorkspaceSwitchRequest(location, target, transferFiles, keepOriginal, conflictChoice,
                            conflictChoice == WorkspaceConflictChoice.Overwrite ? plan.Conflicts.ToHashSet() : null),
                        reporter, ct);
                });
            }
            catch (Exception ex) when (IsDisplayable(ex))
            {
                ShowError(UiText.WorkspaceMoveTitle, ex);
                return;
            }
            if (result == null) return;
            if (result.CleanupWarning != null) PaperDialog.Tell(this, UiText.Workspace, result.CleanupWarning);
            if (result.Succeeded) return;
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

    /// <summary>说明迁移失败的原因，返回用户选择的重试、仅切换目录或取消操作。</summary>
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

    /// <summary>复核当前目录和缺少权限的账户，经管理员确认后授权并刷新结果。</summary>
    private async Task GrantWorkspaceAccessAsync()
    {
        if (_sharedWorkspace.Current is not { } location) return;
        var page = _workspacePage;
        if (_administrator != true)
        {
            PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, UiText.WorkspaceAdminRequired, error: true);
            return;
        }
        var lifetime = _updateLifetime.Token;
        try
        {
            var report = await _sharedWorkspace.CheckAccessAsync(location.CurrentPath, lifetime);
            if (lifetime.IsCancellationRequested || page != _workspacePage || !IsWorkspacePageActive() || location != _sharedWorkspace.Current) return;
            PresentWorkspaceStatus(location, report);
            if (report.AllAllowed || report.Error != null || _administrator != true) return;
            using var permission = new WorkspacePermissionDialog(report.TargetPath, report.Missing, true);
            if (_showAccountDialog(permission) != DialogResult.OK || location != _sharedWorkspace.Current) return;
            var grant = await _sharedWorkspace.GrantAccessAsync(report, lifetime);
            if (lifetime.IsCancellationRequested || page != _workspacePage || !IsWorkspacePageActive() || location != _sharedWorkspace.Current) return;
            if (!grant.Succeeded)
            {
                PaperDialog.Tell(this, UiText.WorkspacePermissionTitle, grant.Error ?? UiText.WorkspaceGrantFailed, error: true);
                return;
            }
            AppendLog(UiText.WorkspaceGrantSuccess);
            _workspaceRefreshRequested = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.WorkspacePermissionTitle, ex); }
    }

    /// <summary>在确定来源、去向和复制或移动后才开始清点；占用重试沿用本次操作。</summary>
    private async void OnWorkspaceFilesSelected(IReadOnlyList<string> paths, DragDropEffects allowed, bool requireConfirmation)
    {
        if (IsDisposed || Disposing || _workspaceBusy || !IsWorkspacePageActive() || _workspaceImport is not { } controls ||
            _sharedWorkspace.Current is not { } location) return;
        try
        {
            var request = controls.Confirm(paths, location.CurrentPath, allowed, requireConfirmation, _showAccountDialog, out bool remember);
            if (request == null || IsDisposed || Disposing) return;
            await RunWorkspaceActionAsync(() => HandleWorkspaceDropAsync(request, remember));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDisplayable(ex)) { ShowError(UiText.Workspace, ex); }
    }

    /// <summary>检查选中的文件，处理重名或占用提示，并显示导入进度和结果。</summary>
    private async Task HandleWorkspaceDropAsync(WorkspaceDropRequest request, bool remember)
    {
        var page = _workspacePage;
        while (true)
        {
            var plan = await _sharedWorkspace.PlanDropAsync(request, _updateLifetime.Token);
            if (IsDisposed || Disposing || page != _workspacePage || !IsWorkspacePageActive()) return;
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
            request = request with { Paths = plan.Selection.Paths };
            if (plan.BlockedByLocks)
            {
                using var locked = new WorkspaceLockedDialog(plan.LockedFiles, allowSwitchOnly: false);
                locked.ShowDialog(this);
                if (locked.Choice != WorkspaceLockedChoice.Retry) return;
                continue;
            }
            WorkspaceConflictChoice choice = WorkspaceConflictChoice.Skip;
            if (plan.HasConflicts)
            {
                using var conflict = new WorkspaceConflictDialog(plan.Conflicts);
                if (conflict.ShowDialog(this) != DialogResult.OK) return;
                choice = conflict.SelectedChoice;
            }
            request = request with
            {
                ApprovedOverwrites = choice == WorkspaceConflictChoice.Overwrite ? plan.Conflicts.ToHashSet() : null,
            };
            WorkspaceDropResult? result = null;
            try
            {
                using var progress = new WorkspaceProgressDialog(request.Mode);
                progress.ShowProgress(this, async (reporter, ct) =>
                {
                    result = await _sharedWorkspace.ImportDroppedAsync(request, choice, reporter, ct);
                });
            }
            catch (OperationCanceledException) when (!_updateLifetime.IsCancellationRequested)
            {
                // 用户在等待跨进程写锁时点了取消，尚未提交第一项。
                PaperDialog.Tell(this, UiText.Workspace, UiText.WorkspaceDropCanceled);
                return;
            }
            if (result == null) return;
            if (result.CleanupWarning != null) PaperDialog.Tell(this, UiText.Workspace, result.CleanupWarning);
            if (result.Ignored)
            {
                AppendLog(UiText.WorkspaceDropIgnored, LogLevel.Info);
                return;
            }
            if (result.Succeeded)
            {
                if (remember && result.Imported) _workspaceImport?.Remember(request.Mode);
                if (!result.Imported) PaperDialog.Tell(this, UiText.Workspace, UiText.WorkspaceDropUnchanged);
                else if (result.Skipped > 0)
                    PaperDialog.Tell(this, UiText.Workspace, string.Format(UiText.WorkspaceDropSummary,
                        result.MovedOrCopied, result.CreatedDirectories, result.Skipped));
                _workspaceRefreshRequested = true;
                return;
            }
            if (result.Outcome == WorkspaceTransferOutcome.Canceled)
            {
                PaperDialog.Tell(this, UiText.Workspace, result.Error ?? UiText.WorkspaceMoveCanceledRolledBack);
                return;
            }
            PaperDialog.Tell(this, UiText.Workspace, result.Error ?? UiText.WorkspaceStatusUnavailable, error: true);
            return;
        }
    }

    /// <summary>账户变更后重新核对工作区权限，页面仍打开时更新提示。</summary>
    private async void RefreshWorkspaceAfterAccountChanged()
    {
        var location = _sharedWorkspace.Current;
        var page = _workspacePage;
        var lifetime = _updateLifetime.Token;
        try
        {
            if (_workspaceBusy)
            {
                _workspaceRefreshRequested = true;
                return;
            }
            var report = await _sharedWorkspace.RefreshAfterAccountChangedAsync(lifetime);
            if (!_workspaceBusy && !lifetime.IsCancellationRequested && page == _workspacePage && location != null &&
                location == _sharedWorkspace.Current) PresentWorkspaceStatus(location, report);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (IsDisplayable(ex))
        { AppendLog(string.Format(UiText.WorkspaceAccessSyncWarning, ex.Message), LogLevel.Warning); }
    }

}
