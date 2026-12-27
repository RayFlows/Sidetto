// 文件职责：将登录方式、凭据编辑器及本次连接意图接到请求协调器，凭据不跨请求保存。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    /// <summary>优先使用本页草稿；没有新输入和保存项时，主桌面沿用原有引导，独立账户提示填写密码。</summary>
    private void ConnectPreview(object? sender, EventArgs e)
    {
        if (CurrentProgress != null) return;
        try
        {
            RequireDisplayedAccount();
            if (_drawerChild is InlineCredentialEditor { Visible: true } editor)
            {
                // 已有凭据页时也以最新一次明确选择为准，包括从观看改回普通连接。
                _watchOnSubmit = _watchRequest;
                if (editor.TryConnectDraft()) return;
            }
            if (_credentialCheck.IsChecking) throw new InvalidOperationException(UiText.CheckInProgress);
            if (!ConfirmHomeAccess()) { ResetEntryMode(); return; }
            var step = _login.Run(_askLoginMethod, message => AppendLog(message, LogLevel.Warning),
                (credentials, method) => StartPreviewConnection(credentials, method),
                message => { RequireDisplayedAccount(); PromptForLogin(message, missing: false); });
            switch (step)
            {
                case LoginStep.Configure when _drawerChild is InlineCredentialEditor { Visible: true }:
                case LoginStep.Missing: PromptForLogin(UiText.EnterPassword, missing: true); break;
                case LoginStep.Configure: ManageCredentials(sender, e); break;
                case LoginStep.Cancel: ResetEntryMode(); break;
            }
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ResetEntryMode();
            ShowError(UiText.ConnectError, ex);
            RefreshSessionStatus();
        }
    }

    /// <summary>已有凭据页时保留草稿，避免再次点击「连接」只返回却没有可见反馈。</summary>
    private void PromptForLogin(string message, bool missing)
    {
        if (missing)
        {
            _presence.Invalidate();
            _homeSaved = false;
        }
        if (_drawerChild is not InlineCredentialEditor { Visible: true })
        {
            _credentialsFromHome = true;
            OpenCredentialPage(!missing);
        }
        (_drawerChild as InlineCredentialEditor)?.PromptForPassword(message, missing);
        AppendLog(message, LogLevel.Warning);
    }

    /// <summary>先完成侧栏收起和首页重绘，再调用 RDP。错误由主窗口呈现，此时凭据编辑页已释放。</summary>
    private void StartPreviewConnection(WindowsChildSessionCredentials? credentials, string loginMethod, bool once = false)
    {
        RequireDisplayedAccount();
        _accounts.Check(credentials);
        if (_accountHome)
        {
            _homeFailure = null;
            GoHome(HomePage.Desktop);
        }
        _singleUseLogin = once;
        _awaitingReconnect = false;
        if (_drawerOpen || _drawerMotion.Enabled)
        {
            SetDrawerOpen(false, animate: false);
            _workspace?.Update();
        }
        long? requestId = null;
        try
        {
            requestId = BindRequest(_watchRequest);
            AppendLog(string.Format(UiText.PreparingConnection, loginMethod, _previewPanel.Settings.Resolution));
            if (AssistantEnabled) _assistant?.RequestOpen();
            if (!PrepareRemoteControl(credentials != null))
            {
                SubmitRequest(requestId.Value, credentials);
            }
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ResetEntryMode();
            if (requestId.HasValue && _connection.Current?.Id != requestId) return;
            RetireRequest();
            CancelRemoteControl();
            ShowError(UiText.ConnectError, ex);
        }
        RefreshSessionNow();
    }

    /// <summary>首页、连接提醒与设置行共用此入口。页面已经打开时保留用户正在填写的草稿。</summary>
    private void ManageCredentials(object? sender, EventArgs e)
    {
        try
        {
            RequireDisplayedAccount();
            if (_drawerChild is InlineCredentialEditor { Visible: true }) return;
            _credentialsFromHome = sender != _credentialsRow;
            OpenCredentialPage(SelectedStore.HasSavedCredentials());
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            ShowError(UiText.ManageCredentialsError, ex);
        }
    }

    /// <summary>在设置侧栏管理当前用户的凭据，保存成功后返回打开凭据的页面。</summary>
    private void OpenCredentialPage(bool hasSavedCredentials)
    {
        if (_settingsDrawer is null || _drawerPages is null) return;
        if (!_accountHome && !_drawerOpen) SetDrawerOpen(true, animate: false);
        var target = _accounts.Selected;
        var original = _accounts.Existing;
        _watchOnSubmit = _watchRequest;
        void VerifyOwner()
        {
            ReadAccounts();
            _accounts.Require(target, original);
        }
        bool ConfirmEditorConnection()
        {
            VerifyOwner();
            if (ConfirmHomeAccess()) return true;
            _watchOnSubmit = false;
            ResetEntryMode();
            return false;
        }
        var editor = new InlineCredentialEditor(_bodyFont, _labelFont, hasSavedCredentials, _credentialCheck,
            credentials =>
            {
                VerifyOwner();
                _vault.Save(_accounts, credentials);
                RefreshCredentialCheck();
                AppendLog(UiText.SavedLocallyUpdated);
                NavigateBack();
                RefreshSessionStatus();
            }, () =>
            {
                VerifyOwner();
                _vault.Delete(_accounts);
                RefreshCredentialCheck();
                AppendLog(UiText.DeletedLocally, LogLevel.Warning);
            }, target, _accounts.Separate, credentials =>
            {
                try
                {
                    VerifyOwner();
                    _watchRequest = _watchOnSubmit;
                    StartPreviewConnection(credentials, UiText.ConnectOnce, once: true);
                }
                finally { ResetEntryMode(); }
            }, credentials =>
            {
                VerifyOwner();
                _accounts.Check(credentials);
            }, _accountHome ? null : AccountOptions(), retained: _accounts.HasSession,
            deleteAccount: !_accountHome && _accounts.Separate && !_accounts.HasSession && _accounts.Administrator is bool admin
                ? () => DeleteAccount(target, admin) : null,
            loginHeading: _accountHome ? SectionHeading(UiText.Credentials, compact: true) : null,
            management: _accountHome ? BuildManagement(target) : null, confirmConnection: ConfirmEditorConnection);
        ShowDrawerPage(_credentialsRow!, editor);
        BindBackgroundClicks(editor);
    }
}
