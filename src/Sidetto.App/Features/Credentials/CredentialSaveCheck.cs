/*
 * 文件职责：侧栏和经典窗口共用的保存前检查。把 Windows 返回的原因转换成用户能处理的提示。
 * 触发时机：只处理用户本次提交的输入。打开设置、读取保存项和连接子会话时都不额外验证。
 * 生命周期：等待 Windows 返回期间可以关闭编辑页。页面已关闭时丢弃结果，保留原来的凭据。
 */
using System.ComponentModel;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class CredentialSaveCheck
{
    private readonly Func<WindowsChildSessionCredentials, Task>? _verify;

    /// <summary>同一个窗口一次只提交一份凭据，等待期间暂停使用旧凭据发起连接。</summary>
    internal bool IsChecking { get; private set; }

    /// <summary>正式窗口在后台交给 Windows 验证。窗口测试提供模拟结果，避免向 Windows 提交测试密码。</summary>
    internal CredentialSaveCheck(Func<WindowsChildSessionCredentials, Task>? verify = null)
    {
        _verify = verify;
    }

    /// <summary>检查通过，或验证服务受限且用户确认继续时，允许原来的编辑页保存本次输入。</summary>
    internal async Task<bool> CanSaveAsync(Control editor, WindowsChildSessionCredentials credentials, Action<string> showError,
        string? expectedSid = null)
    {
        if (IsChecking) return false;
        IsChecking = true;
        try
        {
            if (_verify != null) await _verify(credentials);
            else await Task.Run(() => WindowsChildSessionCredentialVerifier.Verify(credentials, expectedSid));
            return editor.Visible && !editor.IsDisposed;
        }
        catch (Win32Exception error)
        {
            if (editor.IsDisposed || !editor.Visible) return false;
            var (message, canContinue) = Explain(error.NativeErrorCode);
            if (!canContinue)
            {
                showError(message);
                return false;
            }

            // 域不可达、网络登录受限时，Windows 仍有可能允许远程桌面登录。默认取消更改。
            return PaperDialog.Confirm(PaperDialog.FindDialogOwner(editor), UiText.VerificationUnavailable,
                string.Format(UiText.ConfirmUnverified, message), UiText.SaveAnyway)
                && !editor.IsDisposed && editor.Visible;
        }
        finally { IsChecking = false; }
    }

    /// <summary>按 Windows 错误码解释失败原因。密码和 PIN 都可以是纯数字，仅凭输入内容无法区分。</summary>
    internal static (string Message, bool CanContinue) Explain(int error) => error switch
    {
        86 or 1326 => (UiText.BadCredentials, false),
        1317 or 2202 => (UiText.AccountMissing, false),
        1909 => (UiText.AccountLocked, false),
        1331 => (UiText.AccountDisabled, false),
        1793 => (UiText.AccountExpired, false),
        1330 or 1907 => (UiText.ChangePassword, false),
        1328 => (UiText.SignInHours, false),
        1329 => (UiText.DeviceRestriction, false),
        1327 or 1260 => (UiText.AccountRestriction, false),
        1355 => (UiText.DomainUnavailable, false),
        1311 => (UiText.NoLogonServers, true),
        1385 => (UiText.VerificationRestricted, true),
        _ => (string.Format(UiText.VerificationError, error), false),
    };
}
