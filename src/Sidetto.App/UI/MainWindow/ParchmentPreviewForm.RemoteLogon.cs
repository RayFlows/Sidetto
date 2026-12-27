// 文件职责：让标准账户在登录设置和解锁受阻时共用同一份远程桌面授权确认，保持原会话和凭据不变。
using Sidetto.Core.Sessions;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private bool _changingRemoteLogon;
    private Action? _reloadRemoteLogon;

    /// <summary>同时核对本机管理员、当前标准账户和打开页面时的子会话。确认期间的身份变化不能沿用。</summary>
    private IRemoteLogon RequireRemoteLogon(LoginAccount account, SessionId? child)
    {
        if (_administrator != true) throw new InvalidOperationException(UiText.LocalAdminRequired);
        ReadAccounts();
        _accounts.Require(account, child);
        if (!_accounts.Separate || _accounts.Administrator != false || _accounts.RemoteLogon == null)
            throw new InvalidOperationException(UiText.LocalChanged);
        return _accounts.RemoteLogon;
    }

    /// <summary>真实组查询放在后台。回到界面时只更新原页；查询失败不绘制一个看似已关闭的开关。</summary>
    private static Task<RemoteLogonState> ReadRemoteLogonAsync(IRemoteLogon service, LoginAccount account) =>
        service is WindowsLocalAccounts ? Task.Run(() => service.ReadRemoteLogon(account)) :
            Task.FromResult(service.ReadRemoteLogon(account));

    /// <summary>未核实成员关系时保留说明区。外部配置由 Windows 管理，不提供撤销入口。</summary>
    private void AddRemoteLogon(TableLayoutPanel group, LoginAccount account, SessionId? child)
    {
        var rows = new SettingsList(10) { Visible = false };
        var toggle = new SettingsSwitch(UiText.RemoteLogon, _bodyFont) { AutoCheck = false, Enabled = false };
        var note = SettingsCaption.Footnote(UiText.RemoteLogonHint, _labelFont);
        rows.AddRow(toggle);
        group.Controls.Add(rows);
        group.Controls.Add(note);
        int revision = 0;
        async void Reload()
        {
            int read = ++revision;
            toggle.Enabled = false;
            try
            {
                var service = _accounts.RemoteLogon ?? throw new InvalidOperationException(UiText.LocalChanged);
                var state = await ReadRemoteLogonAsync(service, account);
                if (toggle.IsDisposed || read != revision || IsDisposed || Disposing) return;
                _accounts.Require(account, child);
                toggle.Checked = state != RemoteLogonState.Off;
                toggle.Enabled = state != RemoteLogonState.External && _administrator == true;
                note.Text = state == RemoteLogonState.External ? UiText.RemoteLogonExternal : UiText.RemoteLogonHint;
                rows.Visible = true;
            }
            catch (Exception ex) when (IsDisplayable(ex))
            {
                if (toggle.IsDisposed || read != revision || IsDisposed || Disposing) return;
                rows.Visible = false;
                note.Text = UiText.RemoteLogonUnavailable;
            }
        }
        toggle.Click += (_, _) =>
        {
            if (!toggle.Enabled || _drawerChild is not InlineCredentialEditor editor) return;
            editor.MaskPassword();
            ChangeRemoteLogon(account, child, !toggle.Checked, editor);
        };
        _reloadRemoteLogon = Reload;
        toggle.Disposed += (_, _) => { if (_reloadRemoteLogon == Reload) _reloadRemoteLogon = null; };
        Reload();
    }

    /// <summary>在轮询或 RDP 回调退出后再打开对话框，避免嵌套处理连接事件。</summary>
    private void QueueUnlockHelp(long request)
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        BeginInvoke(() => ShowUnlockHelp(request));
    }

    /// <summary>轮到界面处理时，已解锁、断开或切换请求均不再弹窗。</summary>
    internal void ShowUnlockHelp(long request)
    {
        if (IsDisposed || Disposing || !Enabled || _confirmingClose || !_coordinator.IsUnlockDenied(request) ||
            _coordinator.Owner is not { } account || _accounts.Existing is not { } child) return;
        ChangeRemoteLogon(account, child, true, request: request);
    }

    /// <summary>重连引导仅在同次锁屏仍在时有效。用户确认前后都不主动断开、注销或重新提交密码。</summary>
    private async void ChangeRemoteLogon(LoginAccount account, SessionId? child, bool allow,
        InlineCredentialEditor? editor = null, long? request = null)
    {
        if (_changingRemoteLogon || IsDisposed || Disposing) return;
        _changingRemoteLogon = true;
        bool Current() => !IsDisposed && !Disposing && !_confirmingClose && (request.HasValue
            ? _coordinator.IsUnlockDenied(request.Value) : editor is { IsDisposed: false } && _drawerChild == editor);
        try
        {
            var service = RequireRemoteLogon(account, child);
            if (!Current()) return;
            if (request.HasValue)
            {
                var state = await ReadRemoteLogonAsync(service, account);
                if (!Current()) return;
                RequireRemoteLogon(account, child);
                if (!Current()) return;
                if (state != RemoteLogonState.Off)
                {
                    _showError(UiText.RemoteLogon, string.Format(UiText.RemoteLogonPolicy, account.Name));
                    return;
                }
            }
            string reason = request.HasValue ? UiText.RemoteLogonDenied : allow ? UiText.RemoteLogonAdd : UiText.RemoteLogonRemove;
            string scope = allow ? UiText.RemoteLogonScope : UiText.RemoteLogonRemoveHint;
            using var dialog = AccountEditor.ConfirmationDialog(UiText.RemoteLogon,
                string.Format(reason, account.Qualified) + "\n\n" + scope, allow ? UiText.RemoteLogonAllow : UiText.RemoteLogonRevoke);
            if (_showAccountDialog(dialog) != DialogResult.OK || !Current()) return;
            service = RequireRemoteLogon(account, child);
            if (!Current()) return;
            var result = service.SetRemoteLogon(account, child, allow);
            if (!request.HasValue || !Current()) return;
            using var next = new PaperDialog(Program.DisplayName, UiText.RemoteLogon,
                result == RemoteLogonState.Managed ? UiText.RemoteLogonRetry : UiText.RemoteLogonExternal);
            next.AcceptButton = next.CancelButton = next.AddAction(UiText.Ok, DialogResult.OK);
            _showAccountDialog(next);
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            if (!IsDisposed && !Disposing) ShowError(UiText.RemoteLogon, ex);
        }
        finally
        {
            _changingRemoteLogon = false;
            if (!IsDisposed && !Disposing) _reloadRemoteLogon?.Invoke();
        }
    }
}
