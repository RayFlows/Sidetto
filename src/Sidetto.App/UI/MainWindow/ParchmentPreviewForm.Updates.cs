/*
 * 文件职责：管理启动检查与手动检查、更新窗口、版本跳过偏好和退出交接；联网能力只属于桌面应用。
 * 生命周期：连接期间延后主动提示；明确同意后只断开 RDP，绝不借普通关闭流程注销子会话。
 * 持久化：当前用户可关闭启动检查或跳过单一版本，不创建后台服务或计划任务。
 */
using System.Net.Http;
using System.Text.Json;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly ReleaseUpdateFeed _updates;
    private readonly UpdatePreferences _updatePreferences;
    private readonly CancellationTokenSource _updateLifetime = new();
    private SettingsActionRow? _checkUpdates;
    private SettingsSwitch? _startupUpdates, _previewUpdates;
    private Label? _updateStatus;
    private Button? _homeSettings;
    private ReleaseOffer? _updateOffer;
    private ProjectNotice? _pendingNotice;
    private bool _readingNotice, _showingNotice;
    private bool _checkingUpdates;
    private bool _repairing;
    private bool _pendingUpdatePrompt, _preparingUpdate, _exitingForUpdate;
    private ReleaseUpdateWindow? _updateWindow;

    /// <summary>正常启动时只认系统前台窗口。独立桌面验收可提供该桌面的活动窗口。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Form?> UpdateActiveForm { get; init; } = static () => ActiveForm;

    /// <summary>复用现有设置行。离线试装版仍可查看当前版本，但不提供不能完成的联网操作。</summary>
    private void AddUpdateSettings(TableLayoutPanel options)
    {
        SettingsList list = new(topGap: _accountHome ? 2 : SectionGap);
        _startupUpdates = new SettingsSwitch(UiText.CheckOnStartup, _bodyFont)
        {
            Enabled = _updates.IsConfigured, Checked = _updatePreferences.CheckOnStartup(),
        };
        _startupUpdates.CheckedChanged += SaveStartupPreference;
        list.AddRow(_startupUpdates);
        _previewUpdates = new SettingsSwitch(UiText.BetaUpdates, _bodyFont)
        {
            Enabled = _updates.IsConfigured,
            Checked = _updatePreferences.ReceivePrereleases(_updates.IsConfigured ? _updates.Current : null)
        };
        _previewUpdates.CheckedChanged += ChangePreviewPreference;
        list.AddRow(_previewUpdates);
        _checkUpdates = new SettingsActionRow(UiText.CheckNow, _bodyFont, OpenOrCheckUpdate) { Enabled = _updates.IsConfigured };
        list.AddRow(_checkUpdates);
        list.AddRow(new SettingsActionRow(UiText.CheckRepair, _bodyFont, OpenRepair) { Enabled = _updates.ProjectFeed != null });
        options.Controls.Add(list);
        _updateStatus = SettingsCaption.Footnote("", _labelFont);
        options.Controls.Add(_updateStatus);
        SetUpdateStatus(_updates.IsConfigured ? "" : UiText.LocalBuild);
    }

    /// <summary>只在用户确认修复时收回助手，检查和下载期间保持原来的连接。</summary>
    private async void OpenRepair(object? sender, EventArgs e)
    {
        if (_preparingUpdate || _repairing) return;
        if (_updateWindow?.Visible == true) _updateWindow.Hide();
        _repairing = true;
        bool confirmed = false;
        try
        {
            using var repair = new RepairWindow(_updates, _updatePreferences, async owner =>
            {
                confirmed = UpdateConnectionActive();
                if (confirmed && !ConfirmRepairDisconnect(owner)) return false;
                _preparingUpdate = true;
                if (_assistant != null) await _assistant.StopAsync();
                return true;
            });
            repair.Failure += (stage, error) => AppendLog(FailureDetail.Format(stage, error), LogLevel.Error);
            if (repair.ShowDialog(this) != DialogResult.OK || repair.Handoff == null) return;
            if (!confirmed && UpdateConnectionActive() && !ConfirmRepairDisconnect(this)) return;
            Enabled = false;
            if (await CloseForUpdateAsync(repair: true)) repair.Handoff.Commit();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException || IsDisplayable(ex))
        {
            if (ex is not OperationCanceledException)
                AppendLog(FailureDetail.Format(UiText.RepairIncomplete, ex), LogLevel.Error);
            PaperDialog.Tell(IsDisposed ? null : this, UiText.RepairIncomplete, ex.Message, error: true);
        }
        finally
        {
            _repairing = _preparingUpdate = _exitingForUpdate = false;
            if (!IsDisposed) Enabled = true;
        }
    }

    /// <summary>确认后再停止助手、准备安装，取消时仍可以继续使用子会话。</summary>
    private static bool ConfirmRepairDisconnect(Form owner) => PaperDialog.Confirm(owner, UiText.DisconnectRepairPrompt,
        UiText.DisconnectRepairBody, UiText.DisconnectRepair);

    /// <summary>保存接收测试版的选择，撤下上一渠道的候选提示。已经由用户开始的下载或安装可继续完成。</summary>
    private void ChangePreviewPreference(object? sender, EventArgs e)
    {
        _pendingUpdatePrompt = false;
        if (_updateWindow?.HasAcceptedUpdate != true) ResetUpdateOffer();
        try { _updatePreferences.SetPrereleases(_previewUpdates!.Checked); }
        catch (Exception ex) when (UpdatePreferences.IsAccessError(ex))
        { SetUpdateStatus(UiText.SelectionSaveError); }
    }

    /// <summary>清除失效的候选、侧栏提示和旧弹窗，让下一次手动检查重新读取发布列表。</summary>
    private void ResetUpdateOffer()
    {
        _pendingUpdatePrompt = false;
        _updateOffer = null;
        _updateWindow?.Dispose();
        _updateWindow = null;
        if (_checkUpdates != null) _checkUpdates.Text = UiText.CheckNow;
        if (_homeSettings != null) _homeSettings.Text = UiText.Advanced;
        SetUpdateStatus("");
    }

    /// <summary>按用户操作写入开关，持久化失败时在同一区域说明，不影响当前会话。</summary>
    private void SaveStartupPreference(object? sender, EventArgs e)
    {
        if (_startupUpdates?.Checked != true) _pendingUpdatePrompt = false;
        try { _updatePreferences.SetStartup(_startupUpdates!.Checked); }
        catch (Exception ex) when (UpdatePreferences.IsAccessError(ex))
        {
            SetUpdateStatus(UiText.SelectionSaveError);
        }
    }

    /// <summary>手动检查不受「跳过此版本」影响，再次打开现有窗口会保留其下载进度。</summary>
    private async void OpenOrCheckUpdate(object? sender, EventArgs e)
    {
        if (_updateOffer == null) { await CheckUpdatesAsync(); return; }
        ShowUpdateOffer(_updateOffer);
    }

    /// <summary>单窗口同一时刻只发起一次检查。同步期间显示暂无更新，网络出错时提示稍后重试。</summary>
    private async Task CheckUpdatesAsync(bool startup = false)
    {
        if (_checkingUpdates || !_updates.IsConfigured || _checkUpdates == null || _previewUpdates == null) return;
        _checkingUpdates = true;
        _checkUpdates.Enabled = _previewUpdates.Enabled = false;
        SetUpdateStatus(UiText.CheckingUpdates);
        CancellationToken token = _updateLifetime.Token;
        try
        {
            var offer = await _updates.CheckAsync(token, _previewUpdates.Checked);
            if (token.IsCancellationRequested) return;
            if (startup && offer != null && _updatePreferences.IsSkipped(offer.Version.Text))
            {
                SetUpdateStatus(string.Format(UiText.VersionSkipped, offer.Version.Text));
                return;
            }
            _updateOffer = offer;
            if (offer == null) { SetUpdateStatus(UiText.UpToDate); return; }
            _checkUpdates.Text = UiText.ViewUpdate;
            if (_homeSettings != null) _homeSettings.Text = UiText.UpdateBadge;
            SetUpdateStatus(string.Format(UiText.VersionAvailable, offer.Version.Text));
            AppendLog(string.Format(UiText.VersionFound, Program.DisplayName, offer.Version.Text));
            if (!startup && !_repairing) ShowUpdateOffer(offer);
            else if (_startupUpdates?.Checked == true)
            {
                _pendingUpdatePrompt = true;
                TryPresentStartupUpdate();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or JsonException or InvalidDataException or IOException)
        {
            if (token.IsCancellationRequested) return;
            var hint = ex switch
            {
                OperationCanceledException => UiText.UpdateCheckTimeout,
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => UiText.UpdateRateLimited,
                HttpRequestException or HttpIOException => UiText.UpdateCheckNetwork,
                JsonException or InvalidDataException => UiText.UpdateCheckFormat,
                _ => UiText.UpdateCheckError
            };
            SetUpdateStatus(hint);
            AppendLog(FailureDetail.Format($"{UiText.CheckNow} · {hint}", ex), startup ? LogLevel.Warning : LogLevel.Error);
        }
        finally
        {
            _checkingUpdates = false;
            if (!token.IsCancellationRequested && !_checkUpdates.IsDisposed) _checkUpdates.Enabled = _previewUpdates.Enabled = true;
        }
    }

    /// <summary>无论成功、失败还是离线，都在结果旁保留当前正在运行的准确版本。</summary>
    private void SetUpdateStatus(string status)
    {
        if (_updateStatus != null) _updateStatus.Text = string.Format(UiText.InstalledVersion, _updates.Current.Text) +
            (status.Length == 0 ? "" : Environment.NewLine + status);
    }

    /// <summary>公告每次启动只读取一次。关闭更新检查后仍可收到与当前版本有关的重要说明。</summary>
    private async Task CheckProjectNoticeAsync(SignedProjectFeed feed)
    {
        var token = _updateLifetime.Token;
        _readingNotice = true;
        try { _pendingNotice = await feed.ReadNoticeAsync(_updates.Current, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _readingNotice = false; }
        if (!token.IsCancellationRequested && !IsDisposed) TryPresentStartupUpdate();
    }

    /// <summary>公告优先。等用户回到未连接的主窗，避免公告和更新窗口叠在一起。</summary>
    private void TryPresentStartupUpdate()
    {
        if ((_pendingNotice == null && !_pendingUpdatePrompt) || _readingNotice || _showingNotice ||
            UpdateActiveForm() != this || !Enabled || WindowState == FormWindowState.Minimized || _confirmingClose ||
            _repairing || _preparingUpdate || _exitingForUpdate || _updateWindow?.Visible == true || UpdateConnectionActive()) return;
        if (_pendingNotice is { } notice)
        {
            _pendingNotice = null;
            _showingNotice = true;
            try
            {
                if (notice.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() && !_updatePreferences.HasReadNotice(notice.Published))
                {
                    using var dialog = PaperDialog.ProjectNotice(notice.Title, notice.Body, DateTimeOffset.FromUnixTimeSeconds(notice.Published));
                    if (dialog.ShowDialog(this) == DialogResult.OK) _updatePreferences.AcknowledgeNotice(notice.Published);
                }
            }
            catch (Exception ex) when (UpdatePreferences.IsAccessError(ex))
            { AppendLog(UiText.NoticeStateError, LogLevel.Warning); }
            finally { _showingNotice = false; }
            if (_pendingUpdatePrompt && IsHandleCreated) BeginInvoke(TryPresentStartupUpdate);
            return;
        }
        if (_pendingUpdatePrompt && _updateOffer != null) ShowUpdateOffer(_updateOffer);
    }

    /// <summary>更新只需知道是否可能影响预览，不查询登录身份、不核验也不注销子会话。</summary>
    private bool UpdateConnectionActive() => _remoteControl.Active || (_rdpPrepared &&
        _previewPanel.PreviewControl.GetConnectionState() != RdpPreviewConnectionState.Disconnected);

    /// <summary>使用非模态的自有更新窗口。关闭窗口或下载完成不会触发安装。</summary>
    private void ShowUpdateOffer(ReleaseOffer offer)
    {
        _pendingUpdatePrompt = false;
        bool previews = _previewUpdates?.Checked == true;
        _updateWindow ??= new(_updates.Current, offer,
            async (source, progress, cancel) =>
            {
                await CheckOfferAsync(offer, previews, cancel);
                return await StartupUserAccess.AsUser(() =>
                    new UpdateDownload().FetchAsync(offer, source, _updates.SigningKey, progress, cancel));
            },
            async update =>
            {
                await CheckOfferAsync(offer, previews, _updateLifetime.Token);
                await InstallUpdateAsync(update);
            }, () =>
            {
                ResetUpdateOffer();
                SetUpdateStatus(string.Format(UiText.VersionSkipped, offer.Version.Text));
                try { _updatePreferences.Skip(offer.Version.Text); }
                catch (Exception ex) when (UpdatePreferences.IsAccessError(ex))
                { SetUpdateStatus(UiText.SkipSaveError); }
            }, _updateLifetime.Token, () =>
            {
                // 后台下载完成只更新入口；不抢焦点，也不借通知直接开始安装。
                if (_checkUpdates != null) _checkUpdates.Text = UiText.ViewPending;
                if (_homeSettings != null) _homeSettings.Text = UiText.InstallBadge;
                SetUpdateStatus(string.Format(UiText.ReadyToInstall, offer.Version.Text));
            }, preferDomestic: _updatePreferences.PreferDomesticSource(), sourceChanged: SaveDownloadSource,
            report: (message, level) =>
            {
                if (level == LogLevel.Error) SetUpdateStatus(message);
                AppendLog($"{offer.Version.Text} · {message}", level);
            });
        if (!_updateWindow.Visible)
        {
            _updateWindow.StartPosition = FormStartPosition.Manual;
            _updateWindow.Location = new Point(Left + Math.Max(0, (Width - _updateWindow.Width) / 2),
                Top + Math.Max(0, (Height - _updateWindow.Height) / 2));
            _updateWindow.Show(this);
        }
        _updateWindow.Activate();
    }

    /// <summary>撤回已失效的入口。后台下载时只改设置页，前台操作时告诉用户为什么停止。</summary>
    private async Task CheckOfferAsync(ReleaseOffer offer, bool previews, CancellationToken token)
    {
        bool allowed = await _updates.CanProceedAsync(offer, previews, token);
        token.ThrowIfCancellationRequested();
        if (allowed) return;
        string message = UiText.UpdateChanged;
        bool visible = _updateWindow?.Visible == true && ActiveForm == _updateWindow;
        ResetUpdateOffer();
        SetUpdateStatus(message);
        if (visible) PaperDialog.Tell(this, UiText.UpdateChangedTitle, message);
        throw new OperationCanceledException(message);
    }

    /// <summary>切换下载源后立即保存。写入失败时当前窗口仍可从选中的来源下载。</summary>
    private void SaveDownloadSource(bool domestic)
    {
        try { _updatePreferences.SetDownloadSource(domestic); }
        catch (Exception ex) when (UpdatePreferences.IsAccessError(ex))
        { AppendLog(UiText.SourceSaveError, LogLevel.Warning); }
    }

    /// <summary>等待更新器就绪后再断开；若取消、断开超时或关闭被否决，管道不提交，安装便不会开始。</summary>
    private async Task InstallUpdateAsync(VerifiedUpdate update)
    {
        if (_preparingUpdate) return;
        _preparingUpdate = true;
        try
        {
            Enabled = false;
            if (_assistant != null) await _assistant.StopAsync();
            using var handoff = await UpdateHandoff.PrepareAsync(update, _updateLifetime.Token);
            if (!await CloseForUpdateAsync()) return;
            try { handoff.Commit(); }
            catch (IOException)
            {
                // 原窗口已退出，不能再用其状态标签报告管道失败。
                PaperDialog.Tell(null, UiText.UpdateStartError, string.Format(UiText.UpdaterExited, Program.DisplayName), error: true);
            }
        }
        finally
        {
            _preparingUpdate = _exitingForUpdate = false;
            if (!IsDisposed) Enabled = true;
        }
    }

    /// <summary>取得明确同意后断开预览并保留子会话，窗口实际退出后才提交安装。</summary>
    private async Task<bool> CloseForUpdateAsync(bool repair = false)
    {
        if (!repair && UpdateConnectionActive() && !PaperDialog.Confirm(_updateWindow, UiText.DisconnectUpdatePrompt,
            UiText.DisconnectUpdateBody, UiText.DisconnectUpdate)) return false;
        await CloseKeepingChildAsync();
        if (!IsDisposed) throw new InvalidOperationException(UiText.WindowBusy);
        return true;
    }

    /// <summary>更新、修复及语言重启共用的退出流程。断开预览后跳过普通关窗的注销确认。</summary>
    private async Task CloseKeepingChildAsync(bool restartForLanguage = false)
    {
        _recovery.Cancel();
        CancelRemoteControl();
        var preview = _previewPanel.PreviewControl;
        await UpdateDisconnect.WaitAsync(() => preview.DisconnectPending,
            () => _rdpPrepared && preview.GetConnectionState() != RdpPreviewConnectionState.Disconnected,
            preview.DisconnectPreview, _updateLifetime.Token);
        _exitingForUpdate = true;
        Close();
        // 在本次窗口消息返回前记录结果，主消息循环退出后无需再等待异步回调。
        LanguageRestartRequested = restartForLanguage && IsDisposed;
    }
}
