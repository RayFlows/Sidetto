/*
 * 文件职责：在全机安装向导启动前处理 Windows 授权，并把向导的退出码交还给调用者。
 * 运行环境：使用 Windows 10/11 随附的 .NET Framework。安装负载嵌入本文件生成的 EXE。
 * 兼容约定：旧版更新器按普通权限调用安装包，等待本入口退出后才重新打开主窗口。
 */
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("Sidetto Setup")]
[assembly: AssemblyProduct("Sidetto")]

internal static class SetupEntry
{
    private const string OwnerArgument = "/SidettoSetupOwner=";

    /// <summary>用户手动运行安装包时沿用应用语言。首次安装仍由向导提供语言选择。</summary>
    private static string SavedLanguage()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Sidetto"))
            {
                if (key == null) return null;
                switch (key.GetValue("DisplayLanguage", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string)
                {
                    case "en-US": return "/LANG=en";
                    case "zh-CN": return "/LANG=zhcn";
                    case "system": return SystemLanguage();
                    default: return null;
                }
            }
        }
        catch (System.Security.SecurityException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    /// <summary>安装入口沿用主程序的 Windows 显示语言回退规则。</summary>
    private static string SystemLanguage()
    {
        return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "/LANG=zhcn" : "/LANG=en";
    }

    /// <summary>双击先请求当前账户的管理员令牌。取消授权即退出，任何安装文件都还没有写入。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        // 安装向导尚未启动时，优先沿用更新器传入的语言。
        string language = Array.Find(args, a => a.StartsWith("/LANG=", StringComparison.OrdinalIgnoreCase));
        if (language == null)
        {
            language = SavedLanguage();
            if (language != null)
            {
                Array.Resize(ref args, args.Length + 1);
                args[args.Length - 1] = language;
            }
        }
        bool chinese = string.Equals(language ?? SystemLanguage(), "/LANG=zhcn", StringComparison.OrdinalIgnoreCase);
        string title = chinese ? "Sidetto 安装" : "Sidetto Setup";
        // v0.3.0 的更新器仍会带上旧参数，升级时沿用已确认的安装流程。
        bool update = Array.Exists(args, a => string.Equals(a, "/SIDETTOUPDATE=1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "/SIDESTAGEUPDATE=1", StringComparison.OrdinalIgnoreCase))
            && Array.Exists(args, a => string.Equals(a, "/SILENT", StringComparison.OrdinalIgnoreCase));
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                string owner = OwnerArgument + identity.User.Value;
                bool forwardedByUser = args.Length > 0 && args[0].StartsWith(OwnerArgument, StringComparison.OrdinalIgnoreCase);
                if (forwardedByUser)
                {
                    if (!elevated || !string.Equals(args[0], owner, StringComparison.Ordinal))
                        throw new InvalidOperationException(chinese ? "请使用打开安装包的 Windows 账户批准授权。"
                            : "Approve the request with the same Windows account you used to start Setup.");
                    var forwarded = new string[args.Length - 1];
                    Array.Copy(args, 1, forwarded, 0, forwarded.Length);
                    args = forwarded;
                }
                #if ISOLATED_FIXTURE
                else if (!elevated && !update)
#else
                else if (!elevated)
#endif
                {
#if !ISOLATED_FIXTURE
                    string personal = PersonalMigration.Location(Microsoft.Win32.Registry.CurrentUser, PersonalMigration.Record);
                    string machine = PersonalMigration.Location(Microsoft.Win32.Registry.LocalMachine, PersonalMigration.Record);
                    bool legacy = update && PersonalMigration.RouteUpdate(ref args, personal, machine);
                    bool needsLink = legacy && !Array.Exists(args, a => a.Equals("/SIDETTOREGISTEREDRESTART=1", StringComparison.OrdinalIgnoreCase));
                    var previous = machine == null && personal != null
                        ? PersonalMigration.Capture(Microsoft.Win32.Registry.CurrentUser, PersonalMigration.Record, false) : null;
                    if (previous != null && !CheckMove(previous, chinese, title)) return 1;
#endif
                    var request = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                        owner + " " + CommandLine(args)) { UseShellExecute = true, Verb = "runas" };
                    int code = RunAndWait(request);
#if !ISOLATED_FIXTURE
                    if (code == 0 && previous != null)
                    {
                        bool cleaned = FinishMove(previous, needsLink, chinese);
                        if (!cleaned && needsLink) return 1;
                    }
#endif
                    return code;
                }
#if ISOLATED_FIXTURE
                return RunSetup(args, elevated);
#else
                var original = PersonalMigration.Capture(Microsoft.Win32.Registry.LocalMachine, PersonalMigration.Record, true);
                if (original == null && !forwardedByUser &&
                    PersonalMigration.Location(Microsoft.Win32.Registry.CurrentUser, PersonalMigration.Record) != null)
                    throw new InvalidOperationException(chinese
                        ? "请直接双击安装包，再按提示授权。这样更新后才能清理原账户安装的文件。"
                        : "Double-click the installer, then approve the Windows prompt so Setup can remove the old installation from your account.");
                int result = RunSetup(args, elevated);
                if (result == 0 && original != null) FinishMove(original, false, chinese);
                return result;
#endif
            }
        }
        catch (Win32Exception ex)
        {
            if (ex.NativeErrorCode == 1223) return 1223;
            if (!update) MessageBox.Show(ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return ex.NativeErrorCode;
        }
        catch (Exception ex)
        {
            if (!update) MessageBox.Show(ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>旧程序仍在运行或记录不完整时先停在原安装，避免完成后留下两份程序。</summary>
    private static bool CheckMove(PersonalMigration previous, bool chinese, string title)
    {
        try
        {
            if (previous.ReadyForMove()) return true;
            MessageBox.Show(chinese
                ? "旧版 Sidetto 的安装记录与文件不一致。请先修复旧版，再重新运行安装包。"
                : "The previous Sidetto installation doesn't match its records. Repair it before running Setup again.",
                title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
            MessageBox.Show(chinese
                ? "无法替换旧版的程序文件。请先退出 Sidetto 和子会话助手，再重试。"
                : "Setup can't replace the old files. Exit Sidetto and the child session assistant, then try again.",
                title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return false;
    }

    /// <summary>新版已经安装。旧文件无法清理时单独说明，不让旧更新器误启动原版。</summary>
    private static bool FinishMove(PersonalMigration previous, bool legacy, bool chinese)
    {
        try
        {
            if (previous.Complete(Microsoft.Win32.Registry.LocalMachine, legacy)) return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        MessageBox.Show(chinese
            ? "新版已安装，原目录中还有文件未能清理。请从开始菜单打开新版 Sidetto。"
            : "Sidetto was installed, but some files remain in the old folder. Open the new version from the Start menu.",
            chinese ? "Sidetto 更新" : "Sidetto Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    /// <summary>只释放内嵌的固定向导。授权后使用受保护的系统程序目录暂存，普通更新使用本账户的临时目录。</summary>
    private static int RunSetup(string[] args, bool elevated)
    {
        string root = elevated ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) : Path.GetTempPath();
        string stage = Path.Combine(root, "Sidetto-Setup-" + Guid.NewGuid().ToString("N"));
        string setup = Path.Combine(stage, "Setup.exe");
        Directory.CreateDirectory(stage);
        try
        {
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("Sidetto.InnoSetup"))
            using (var output = new FileStream(setup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                payload.CopyTo(output);
            return RunAndWait(new ProcessStartInfo(setup, CommandLine(args))
                { UseShellExecute = false, WorkingDirectory = stage });
        }
        finally
        {
            // 只移除本次创建的文件和空目录，清理失败不覆盖向导实际退出码。
            try { File.Delete(setup); Directory.Delete(stage); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>逐项执行 Windows 命令行的引号和反斜杠转义，保留含空格的安装目录与日志路径。</summary>
    private static string CommandLine(string[] args)
    {
        var command = new StringBuilder();
        foreach (string arg in args)
        {
            if (command.Length > 0) command.Append(' ');
            command.Append('"');
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                command.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                command.Append(c);
                slashes = 0;
            }
            command.Append('\\', slashes * 2).Append('"');
        }
        return command.ToString();
    }

    /// <summary>等待实际子进程完成，把取消、安装失败或成功的结果完整传回资源管理器或旧更新器。</summary>
    private static int RunAndWait(ProcessStartInfo start)
    {
        using (var child = Process.Start(start))
        {
            child.WaitForExit();
            return child.ExitCode;
        }
    }
}
