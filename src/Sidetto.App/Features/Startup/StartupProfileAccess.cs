// 文件职责：只在用户点「加载启动项」后，以对应独立账户的普通身份启动固定、无界面的个人启动项工具。
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using Sidetto.Core.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>绑定页面打开时的主桌面、独立账户和已有子会话；尚未连接时不能悄悄换到新建的子会话。</summary>
internal sealed record StartupProfileAccess(LoginAccount Owner, LoginAccount Account, SessionBinding Binding)
{
    /// <summary>打开、重新扫描或写入前，按本机登记、实际登录者和 SID 验证；主桌面和未核实状态一律拒绝。</summary>
    internal void Require(SessionAccounts accounts)
    {
        if (!accounts.Access.Independent || accounts.Desktop != Owner || accounts.Selected != Account ||
            accounts.Binding != Binding || Account.Sid == Owner.Sid || !accounts.Administrator.HasValue)
            throw new InvalidOperationException(UiText.OwnerMismatch);
    }

    /// <summary>由工作线程重新取快照，不依赖 UI 的上一次轮询结果。</summary>
    internal void RequireCurrent()
    {
        if (!StartupElevation.IsAdministrator() || Account.Domain != Environment.MachineName)
            throw new InvalidOperationException(UiText.OwnerMismatch);
        var local = new WindowsLocalAccounts(StartupElevation.SettingsKey);
        Require(new SessionAccounts(local).Inspect(new WindowsSessionInspector()).Accounts);
    }

    /// <summary>工具只能是当前受保护的全机安装版主程序；不能由调用方指定可执行文件。</summary>
    internal static string RequireInstalled()
    {
        var installation = UpdateInstallation.Read(DesktopRestart.UninstallKey);
        string binary = Path.Combine(installation.Directory, StartupElevation.ExecutableName);
        if (!installation.Machine || !DesktopRestart.IsInstalledDirectory(installation.Directory, AppContext.BaseDirectory) ||
            !string.Equals(binary, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
            File.GetAttributes(binary).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(UiText.IndependentStartupInstall);
        return binary;
    }

    /// <summary>配置文件由 Windows 按 SID 登记。尚未首次登录的账户没有个人启动项，不能代用宿主目录。</summary>
    internal static string Profile(SecurityIdentifier sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid.Value);
        if (key?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)
            throw new InvalidOperationException(UiText.IndependentStartupNoProfile);
        if (path.StartsWith(@"%SystemDrive%\", StringComparison.OrdinalIgnoreCase))
            path = Environment.SystemDirectory[..2] + path["%SystemDrive%".Length..];
        if (path.Length < 4 || !Path.IsPathFullyQualified(path) || path[1] != ':' || path[2] != '\\' ||
            path.IndexOf(':', 2) >= 0 || Path.GetFullPath(path) != path ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidOperationException(UiText.OwnerMismatch);
        return Path.TrimEndingDirectorySeparator(path);
    }

    /// <summary>不继承管理员窗口的环境、路径、调试和运行时启动变量。用户可写位置仅由目标普通进程访问。</summary>
    internal ProcessStartInfo Prepare(string image, string profile, Guid id)
    {
        var info = new ProcessStartInfo(image)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(image)!,
            UserName = Account.Name, Domain = Account.Domain, LoadUserProfile = true
        };
        info.ArgumentList.Add(StartupProfilePipe.Argument);
        info.ArgumentList.Add(id.ToString("N"));
        info.Environment.Clear();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment["SystemRoot"] = info.Environment["windir"] = windows;
        info.Environment["SystemDrive"] = windows[..2];
        info.Environment["PATH"] = Environment.SystemDirectory + ";" + windows;
        info.Environment["ProgramFiles"] = info.Environment["ProgramW6432"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        info.Environment["ProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        info.Environment["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        info.Environment["COMPUTERNAME"] = Environment.MachineName;
        info.Environment["USERNAME"] = Account.Name;
        info.Environment["USERDOMAIN"] = Account.Domain;
        info.Environment["USERPROFILE"] = profile;
        info.Environment["HOMEDRIVE"] = profile[..2];
        info.Environment["HOMEPATH"] = profile[2..];
        info.Environment["APPDATA"] = Path.Combine(profile, @"AppData\Roaming");
        info.Environment["LOCALAPPDATA"] = Path.Combine(profile, @"AppData\Local");
        info.Environment["TEMP"] = info.Environment["TMP"] = Path.Combine(profile, @"AppData\Local\Temp");
        return info;
    }

    /// <summary>仅尝试一次该本机账户，Windows 负责加载它的 HKCU；不通过参数、环境或管道传递密码。</summary>
    internal Process Start(Guid id, WindowsChildSessionCredentials credentials)
    {
        RequireCurrent();
        if (!Account.Name.Equals(credentials.UserName, StringComparison.OrdinalIgnoreCase) ||
            credentials.Domain is not ("" or ".") && !Account.Domain.Equals(credentials.Domain, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.WrongSavedOwner);
        var info = Prepare(RequireInstalled(), Profile(new SecurityIdentifier(Account.Sid)), id);
        using var secret = credentials.CopyPassword();
        info.Password = secret;
        try { return Process.Start(info) ?? throw new IOException(UiText.IndependentStartupRetry); }
        catch (Win32Exception error)
        {
            string message = error.NativeErrorCode switch
            {
                1058 or 1060 or 1062 => UiText.IndependentStartupLogonService,
                1385 => UiText.IndependentStartupLogonDenied,
                _ => CredentialSaveCheck.Explain(error.NativeErrorCode).Message
            };
            throw new InvalidOperationException(message, error);
        }
    }
}
