/*
 * 文件职责：验证同一桌面重复启动、等待授权、唤回窗口和关窗后重新启动。
 * 每项测试使用独立目录标识，不弹出 UAC，不访问正在使用的主窗口。
 */
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class DesktopInstanceTests
{
    /// <summary>用随机目录区分每次测试的窗口，无需实际创建目录。</summary>
    private static string NewName() => DesktopInstance.Name("test", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

    /// <summary>授权期间连点只请求一次，取消后可以重新发起授权。</summary>
    [TestMethod]
    public void OnlyOnePromptWhileFirstLaunchIsWaiting()
    {
        string name = NewName();
        int result = DesktopInstance.RequestOnce(name, () =>
        {
            Assert.AreEqual(0, DesktopInstance.RequestOnce(name, () => throw new AssertFailedException()));
            return StartupElevation.DifferentAccountExitCode;
        });
        Assert.AreEqual(StartupElevation.DifferentAccountExitCode, result);
        Assert.AreEqual(1, DesktopInstance.RequestOnce(name, () => 1));
    }

    /// <summary>窗口显示前后都可以收到重复启动的通知，关窗后可以重新打开。</summary>
    [TestMethod]
    public void RepeatedLaunchBeforeWindowShownIsDeliveredAndDoesNotRequestElevation()
    {
        string name = NewName();
        using var signal = new AutoResetEvent(false);
        using (var first = DesktopInstance.TryAcquire(name))
        {
            Assert.IsNotNull(first);
            Assert.AreEqual(0, DesktopInstance.RequestOnce(name, () => throw new AssertFailedException()));
            first.Listen(() => signal.Set());
            Assert.IsTrue(signal.WaitOne(3000));
            using var second = DesktopInstance.TryAcquire(name);
            Assert.IsNull(second);
            Assert.IsTrue(signal.WaitOne(3000));
        }
        using var reopened = DesktopInstance.TryAcquire(name);
        Assert.IsNotNull(reopened);
    }

    /// <summary>同时启动多个进程时，只有一个能取得显示主窗口的资格。</summary>
    [TestMethod]
    public void ConcurrentLaunchesChooseOneOwner()
    {
        string name = NewName();
        var instances = new DesktopInstance?[16];
        try
        {
            Parallel.For(0, instances.Length, i => instances[i] = DesktopInstance.TryAcquire(name));
            Assert.AreEqual(1, instances.Count(item => item != null));
        }
        finally { foreach (var item in instances) item?.Dispose(); }
    }

    /// <summary>同一目录的大小写和末尾分隔符不影响判断，其他账户和目录独立运行。</summary>
    [TestMethod]
    public void InstanceIsLocalToAccountSessionAndInstallDirectory()
    {
        string name = DesktopInstance.Name("A", @"C:\Programs\SideStage");
        StringAssert.StartsWith(name, @"Local\");
        Assert.AreEqual(name, DesktopInstance.Name("A", @"c:\programs\sidestage\"));
        Assert.AreNotEqual(name, DesktopInstance.Name("B", @"C:\Programs\SideStage"));
        Assert.AreNotEqual(name, DesktopInstance.Name("A", @"C:\Dev\Sidetto"));
    }
}
