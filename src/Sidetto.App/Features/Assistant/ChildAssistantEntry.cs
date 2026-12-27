// 文件职责：双击 Sidetto 时，在当前子会话唤回助手。只查询主桌面的会话判定，不转发命令或用户数据。
using System.Diagnostics;
using System.Security.Principal;
using Sidetto.Core.Platform.Windows;
using Sidetto.SessionIdentity;

namespace Sidetto.App;

internal static class ChildAssistantEntry
{
    internal const string LocalArgument = "--local-assistant";
    internal static string Show
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return @"Local\Sidetto.Assistant.Show." + identity.User!.Value;
        }
    }

    /// <summary>主桌面账户只在自己名下的会话中回答。普通权限也能分流，不改变启动项授权。</summary>
    internal static ChildSessionBroker Listen()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var sid = identity.User!;
        return new(Name(sid.Value, process.SessionId), ChildSessionBroker.QueryChild);
    }

    /// <summary>两个主桌面用不同的会话编号分别核对。</summary>
    private static string Name(string sid, int id) => $"Sidetto.Assistant.Check.{sid}.{id}";

    /// <summary>只把其他会话的同名进程当作候选，核对管道所有者和主桌面返回的实际会话关系。</summary>
    internal static bool IsSameAccountChild()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var current = Process.GetCurrentProcess();
        string sid = identity.User!.Value;
        var candidates = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("Sidetto"))
        using (process)
        {
            try { if (process.SessionId != current.SessionId && process.SessionId > 0) candidates.Add(process.SessionId); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return candidates.Any(id => ChildSessionProof.Ask(Name(sid, id), owner => owner == sid));
    }

    /// <summary>启动项要求管理员判定，打开助手也接受只读路由。</summary>
    private static bool Independent() => ChildSessionProof.IsIndependent(false) || ChildSessionProof.IsIndependent(true);

    /// <summary>已运行的助手优先。独立账户单独登录 Windows 时没有子会话判定，走完整主程序。</summary>
    internal static bool OpenIfChild()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(Show, out var existing))
            {
                using (existing) existing.Set();
                return true;
            }
            if (!IsSameAccountChild() && !Independent()) return false;
            var launch = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, AssistantLink.ExecutableName))
            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            launch.ArgumentList.Add(LocalArgument);
            using var child = Process.Start(launch) ?? throw new IOException();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        { MessageBox.Show(UiText.AssistantLaunchFailed, Program.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        return true;
    }

    /// <summary>独立打开时仅展示本会话信息。启动项编辑器以当前普通用户身份再次核对归属。</summary>
    internal static int Run()
    {
        DisplayLanguage.Apply(DisplayLanguage.Read(StartupElevation.SettingsKey, StartupElevation.LegacySettingsKey,
            registration: DesktopRestart.UninstallKey));
        if (StartupElevation.IsAdministrator())
        {
            MessageBox.Show(UiText.StartupToolAsUser, Program.DisplayName);
            return 1;
        }
        bool independent = Independent();
        if (!independent && !IsSameAccountChild()) return 1;
        string show = Show;
        using var instance = DesktopInstance.TryAcquire(show);
        if (instance == null) return 0;
        using var process = Process.GetCurrentProcess();
        var local = new WindowsLocalAccounts(StartupElevation.SettingsKey);
        if (!local.Matches(local.Desktop, new WindowsSessionInspector().GetCurrentSession().Id)) return 1;
        ApplicationConfiguration.Initialize();
        int session = process.SessionId;
        var mode = independent ? AssistantMode.Independent : AssistantMode.SameAccount;
        using var window = new AssistantWindow(session, _ => { }, mode, local.Desktop.Name);
        var state = new AssistantStatus(UiText.Connected, "", "", false, false, false, false, "", "");
        window.Start(state);
        instance.Listen(window.RequestOpen);
        using var handoff = AssistantHandoff.Listen(show, mode,
            () => AssistantHandoff.IsOffered(local.Desktop.Sid, (uint)session), window.Post, window.ShutDown);
        using var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            bool valid = await Task.Run(() => independent ? Independent() : IsSameAccountChild());
            if (window.IsDisposed) return;
            if (!valid && !window.Visible) { window.ShutDown(); return; }
            window.UpdateStatus(state with { Connection = valid ? UiText.Connected : UiText.AssistantLinkLost });
            timer.Start();
        };
        timer.Start();
        window.FormClosed += (_, _) => Application.ExitThread();
        Application.Run();
        return 0;
    }
}
