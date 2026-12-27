/*
 * 文件名称：StartupElevationTests.cs
 * 文件职责：验证启动权限、单次授权、账户一致性和启动器交接。
 * 验收边界：只使用随机注册表子项和模拟授权进程，不触发系统 UAC。
 */
using Microsoft.VisualStudio.TestTools.UnitTesting;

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

    /// <summary>旧的普通入口也必须交给同一用户授权。取消、授权失败或其他账户均不可退回普通窗口。</summary>
    [TestMethod]
    [DataRow(null, 0)]
    [DataRow("--standard", 1223)]
    [DataRow("--classic", StartupElevation.DifferentAccountExitCode)]
    [DataRow(null, 5)]
    public void InitialLaunchAlwaysLeavesWindowToAuthorizedProcess(string? arg, int exit)
    {
        int calls = 0;
        var route = StartupElevation.Choose(arg == null ? [] : [arg], false, User, (classic, sid) =>
        {
            calls++;
            Assert.AreEqual(arg == "--classic", classic);
            Assert.AreEqual(User, sid);
            return exit;
        });
        Assert.AreEqual(1, calls);
        Assert.AreEqual(StartupRoute.Exit, route);
    }

    /// <summary>伪造或残缺的交接参数不允许进入首页，也不能重复申请授权。</summary>
    [TestMethod]
    public void OnlySameAccountAdministratorCanOpenHome()
    {
        StartupRoute Run(string[] args, bool elevated) =>
            StartupElevation.Choose(args, elevated, User, (_, _) => throw new AssertFailedException());
        Assert.AreEqual(StartupRoute.Home, Run([], true));
        Assert.AreEqual(StartupRoute.Home, Run(["--classic"], true));
        Assert.AreEqual(StartupRoute.Exit, Run(["--unknown"], false));
        Assert.AreEqual(StartupRoute.Home, Run(["--authorized-window", User], true));
        Assert.AreEqual(StartupRoute.DifferentAccount, Run(["--authorized-window"], true));
        Assert.AreEqual(StartupRoute.DifferentAccount, Run(["--authorized-window", User], false));
        Assert.AreEqual(StartupRoute.DifferentAccount, Run(["--authorized-window", User + "1"], true));
    }
}
