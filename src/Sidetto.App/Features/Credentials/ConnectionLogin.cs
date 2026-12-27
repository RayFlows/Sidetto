// 文件职责：在已核实的身份下决定使用保存项、打开编辑器还是由 Windows 登录。界面提示不能决定凭据归属。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal enum LoginStep { Submitted, Configure, Missing, Unavailable, Cancel }

internal sealed class ConnectionLogin(SessionAccounts accounts, AccountVault vault, CredentialConnectionGuide guide)
{
    /// <summary>只在提交期间借出凭据。账户变化、弹窗取消和原生提交异常均不保留读取的密码。</summary>
    internal LoginStep Run(Func<(CredentialChoice Choice, bool Remember)> ask, Action<string> warn,
        Action<WindowsChildSessionCredentials?, string> submit, Action<string> unreadable)
    {
        var target = accounts.Selected;
        var session = accounts.Existing;
        accounts.Require(target, session);
        WindowsChildSessionCredentials? value;
        try
        {
            if (accounts.Separate && !vault.For(accounts).HasSavedCredentials()) return LoginStep.Missing;
            value = vault.ReadForConnection(accounts);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or System.ComponentModel.Win32Exception or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            accounts.Require(target, session);
            unreadable(ex.Message);
            return LoginStep.Unavailable;
        }
        using var saved = value;
        if (saved != null)
        {
            accounts.Require(target, session);
            submit(saved, UiText.SavedCredentials);
            return LoginStep.Submitted;
        }
        if (accounts.Separate) return LoginStep.Missing;
        var choice = guide.Choose(ask, warn);
        if (choice == CredentialChoice.Cancel) return LoginStep.Cancel;
        accounts.Require(target, session);
        if (choice == CredentialChoice.Configure) return LoginStep.Configure;
        if (choice != CredentialChoice.Direct) return LoginStep.Cancel;
        submit(null, UiText.CurrentUser);
        return LoginStep.Submitted;
    }
}
