/*
 * 文件名称：ParchmentPreviewForm.Close.cs
 * 文件职责：统一窗口关闭键、Alt+F4 与任务栏关闭命令的确认流程。
 * 操作边界：用户确认前保留当前连接。只有本次连接已绑定且 Windows 仍可核验的子会话才可注销。
 * 失败处理：注销失败或目标变化时保留窗口并记录错误，供用户处置。
 */
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private bool _confirmingClose;

    /// <summary>处理用户关闭窗口的请求。暂停状态轮询，防止确认期间自动重连改变目标。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || e.CloseReason != CloseReason.UserClosing) return;
        if (_changingStartupItems)
        {
            e.Cancel = true;
            AppendLog(UiText.StartupPending);
            return;
        }
        // 更新、修复和语言重启都已等到 ActiveX 断开，保留子会话。
        if (_exitingForUpdate) return;
        if (_preparingUpdate) { e.Cancel = true; return; }
        if (_confirmingClose) { e.Cancel = true; return; }
        _confirmingClose = true;
        _recovery.Cancel();
        try
        {
            var account = _displayAccount;
            e.Cancel = !PreviewClose.Confirm(ReadCloseState, AskClose, id =>
                SignOutVerified(account ?? throw new InvalidOperationException(UiText.OwnerMismatch), id));
            if (!e.Cancel) CancelRemoteControl();
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            e.Cancel = true;
            ShowError(UiText.CloseFailed, ex);
        }
        finally { _confirmingClose = false; }
    }

    /// <summary>读取此窗口的连接状态和绑定目标，检查子会话仍归属于当前主桌面。</summary>
    private CloseTarget ReadCloseState()
    {
        var control = _previewPanel.PreviewControl;
        var state = control.GetConnectionState();
        if (state == RdpPreviewConnectionState.Disconnected) return ReadBackgroundChild();
        if (state == RdpPreviewConnectionState.Connected && control.VerifiedConnectionTarget == null)
        {
            try { control.VerifyConnectedChildSession(); }
            catch (InvalidOperationException) { control.CanPresentChildSignIn(); }
        }
        if (state != RdpPreviewConnectionState.Connected || control.DisconnectPending ||
            control.VerifiedConnectionTarget is not { } bound || _displayAccount != _connectingAccount)
            return new(true, null);
        var child = _sessionInspector.TryGetChildSession();
        return new(true, bound, VerifiedForExit(child, bound));
    }

    /// <summary>只允许注销首页显示的原账户、原子会话，最后提交仍由 SignOutVerified 再读 Windows 身份。</summary>
    private bool VerifiedForExit(SessionSnapshot? child, SessionId id) =>
        _canLogoff && _displayAccount != null && _displayAccount == _accounts.Selected &&
        _accounts.Problem == null && _displaySession == id && _accounts.Existing == id &&
        SessionStatus.MatchesChild(child, id, _sessionInspector.GetCurrentSession);

    /// <summary>已断开的会话也能从退出框选择注销。归属未确认时仅提供保留。</summary>
    private CloseTarget ReadBackgroundChild()
    {
        try
        {
            var child = _sessionInspector.TryGetChildSession();
            var target = child == null ? null : SessionStatus.ExistingChildId(child, _sessionInspector.GetCurrentSession().Id);
            return new(false, target, target is { } id && VerifiedForExit(child, id));
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            AppendLog(string.Format(UiText.CloseStatusError, ex.Message), LogLevel.Warning);
            return new(false, _displaySession);
        }
    }

    /// <summary>回车保留子会话，Esc 或关闭确认框取消退出。只有明确点击注销才结束程序。</summary>
    private ExitChoice AskClose(CloseTarget target)
    {
        using var dialog = ExitDialog(target, _displayAccount?.Name ?? "");
        return _showAccountDialog(dialog) switch
        {
            DialogResult.OK => ExitChoice.Keep,
            DialogResult.Yes when target.CanSignOut => ExitChoice.SignOut,
            _ => ExitChoice.Cancel
        };
    }

    /// <summary>三项操作放在同一排，保留为默认操作；未核实时不显示注销按钮。</summary>
    internal static PaperDialog ExitDialog(CloseTarget target, string account)
    {
        string body = target.CanSignOut ? string.Format(UiText.ExitChoiceDetails, account, target.Child!.Value.Value)
            : target.Active ? UiText.CloseUnverified : string.Format(UiText.CloseOnlyBody, Program.DisplayName);
        var dialog = new PaperDialog(Program.DisplayName, string.Format(UiText.CloseTitle, Program.DisplayName), body, width: 490);
        var keep = dialog.AddAction(UiText.KeepSessionExit, DialogResult.OK, accent: true);
        if (target.CanSignOut) dialog.AddAction(UiText.SignOutClose, DialogResult.Yes);
        dialog.CancelButton = dialog.AddAction(UiText.Cancel, DialogResult.Cancel);
        dialog.AcceptButton = keep;
        dialog.ActiveControl = keep;
        return dialog;
    }
}
