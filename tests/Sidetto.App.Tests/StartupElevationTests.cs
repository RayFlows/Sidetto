/*
 * 文件名称：StartupElevationTests.cs
 * 文件职责：验证启动偏好、单次授权、账户一致性和启动器交接。
 * 验收边界：只使用随机注册表子项和模拟授权进程，不触发系统 UAC。
 */
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class StartupElevationTests
{
    private const string User = "S-1-5-21-1000";

    /// <summary>核对 Windows 确认框收到的文件名与实际生成的桌面宿主一致，不触发 UAC。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ElevationUsesSidettoExecutable(bool classic)
    {
        var request = StartupElevation.CreateRequest(classic, User, Guid.NewGuid());
        Assert.IsTrue(request.UseShellExecute);
        Assert.AreEqual("runas", request.Verb);
        Assert.AreEqual(Path.Combine(AppContext.BaseDirectory, "Sidetto.exe"), request.FileName);
        Assert.AreEqual(typeof(StartupElevation).Assembly.GetName().Name + ".exe", Path.GetFileName(request.FileName));
        Assert.AreEqual(classic, request.ArgumentList.Contains("--classic"));
        Assert.IsFalse(request.ArgumentList.Any(item => item.StartsWith("--waiting-launcher=", StringComparison.Ordinal)));
    }

    /// <summary>模拟同一用户授权成功，启动器应在窗口进程仍然运行时结束等待。</summary>
    [TestMethod]
    public void AcceptedWindowReleasesOnlyItsOwnLauncher()
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        using var other = new EventWaitHandle(false, EventResetMode.AutoReset, StartupElevation.ReadyName(Guid.NewGuid()));
        Guid id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, StartupElevation.ReadyName(id));
        var request = StartupElevation.CreateRequest(true, User, id);
        StartupElevation.ConfirmLaunch(request.ArgumentList.ToArray());
        // 等待超时同样返回 0，先核对这次授权确实有回执，再交给启动器消费。
        Assert.IsTrue(ready.WaitOne(0));
        ready.Set();
        Assert.AreEqual(0, StartupElevation.WaitForAcceptance(current, ready));
        Assert.IsFalse(ready.WaitOne(0));
        Assert.IsFalse(other.WaitOne(0));
        Assert.IsFalse(current.HasExited);
    }

    /// <summary>验证新用户默认请求管理员权限，关闭与重新开启可由另一次启动读取。</summary>
    [TestMethod]
    public void PreferenceSurvivesRestart()
    {
        string path = $@"Software\Sidetto.Tests\{Guid.NewGuid():N}";
        try
        {
            Assert.IsTrue(StartupElevation.IsEnabled(path));
            StartupElevation.SetEnabled(path, false);
            Assert.IsFalse(StartupElevation.IsEnabled(path));
            StartupElevation.SetEnabled(path, true);
            Assert.IsTrue(StartupElevation.IsEnabled(path));
        }
        finally { Registry.CurrentUser.DeleteSubKey(path, false); }
    }

    /// <summary>取消授权时继续普通启动，交接成功后启动器退出。</summary>
    [TestMethod]
    public void InitialLaunchAsksOnceAndRoutesChildExit()
    {
        var calls = new List<bool>();
        StartupRoute Run(bool classic, int exit) => StartupElevation.Choose(classic ? ["--classic"] : [], false, User,
            () => true, (mode, sid) => { calls.Add(mode); Assert.AreEqual(User, sid); return exit; });
        Assert.AreEqual(StartupRoute.Home, Run(false, StartupElevation.DifferentAccountExitCode));
        Assert.AreEqual(StartupRoute.Exit, Run(true, 0));
        Assert.AreEqual(StartupRoute.Exit, Run(false, 0));
        CollectionAssert.AreEqual(new[] { false, true, false }, calls);
    }

    /// <summary>免授权入口和已处理过授权的进程不二次弹窗，换账户授权时退回原窗口。</summary>
    [TestMethod]
    public void OptOutAndGrantedLaunchDoNotPromptAgain()
    {
        StartupRoute Run(string[] args, bool elevated, bool enabled = true) =>
            StartupElevation.Choose(args, elevated, User, () => enabled, (_, _) => throw new AssertFailedException());
        Assert.AreEqual(StartupRoute.Home, Run([], false, false));
        Assert.AreEqual(StartupRoute.Home, Run([], true));
        Assert.AreEqual(StartupRoute.Home, Run(["--standard"], false));
        Assert.AreEqual(StartupRoute.Home, Run(["--authorized-window", User], true));
        Assert.AreEqual(StartupRoute.DifferentAccount, Run(["--authorized-window", User], false));
        Assert.AreEqual(StartupRoute.DifferentAccount, Run(["--authorized-window", User + "1"], true));
    }
}
