// 文件职责：模拟登录、锁屏、观看和重连期间的远端显示通知，不接触真实会话和输入。
using System.Runtime.InteropServices;
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class DesktopResolutionCheckTests
{
    private static readonly SessionId Child = new(5);
    private readonly List<(string Message, LogLevel Level)> _log = [];
    private readonly List<string> _warnings = [];

    /// <summary>用真实请求状态过滤未核验及锁定的子会话。同一桌面切换观看和解锁只记一次。</summary>
    [TestMethod]
    [DataRow("desktop", false)]
    [DataRow("independent", true)]
    public void OnlyReadsTheVerifiedDesktopOnce(string sid, bool watch)
    {
        var state = new SessionConnection();
        var target = new SessionBinding(new(1), sid, Child);
        long id = state.Begin(target with { Child = null }, watch);
        int reads = 0;
        var display = new RemoteDesktopDisplay(new(1366, 768), () => { reads++; return new Size(1366, 768); });
        var check = new DesktopResolutionCheck(child => child == Child && state.CanOperate(id, target) ? display : null,
            (text, level) => _log.Add((text, level)), _warnings.Add);
        state.Receive(id, new(RdpPreviewEvent.LoginComplete));
        check.Observe(Child);
        state.Observe(id, target, false, true, false);
        check.Observe(Child);
        Assert.AreEqual(0, reads);
        state.Observe(id, target, true, false, watch);
        check.Observe(Child);
        state.SetWatch(id, !watch);
        check.Observe(Child);
        state.Observe(id, target, false, true, false);
        state.Observe(id, target, true, false, !watch);
        check.Observe(Child);
        Assert.AreEqual(1, reads);
        Assert.AreEqual((string.Format(UiText.ChildResolutionVerified, display.Requested), LogLevel.Info), _log.Single());
        Assert.IsEmpty(_warnings);
    }

    /// <summary>只差一个像素也提示两组尺寸；重新连接即使复用编号也丢弃旧回调，恢复后正常记录。</summary>
    [TestMethod]
    public void ExactPixelMismatchAndReconnectUseTheCurrentConnection()
    {
        var first = new RemoteDesktopDisplay(new(1920, 1080), () => null);
        var current = first;
        var check = new DesktopResolutionCheck(_ => current, (text, level) => _log.Add((text, level)), _warnings.Add);
        first.OnSizeChange(1919, 1080);
        first.OnSizeChange(0, 0);
        check.Observe(Child);
        check.Observe(Child);
        Assert.AreEqual((string.Format(UiText.DesktopSize, 1919, 1080, 1920, 1080), LogLevel.Warning), _log.Single());
        var lines = _warnings.Single().Split('\n');
        Assert.AreEqual(2, lines.Length);
        StringAssert.Contains(lines[0], "1920×1080");
        StringAssert.Contains(lines[1], "1919×1080");
        current = new(new(2560, 1440), () => new Size(1919, 1080));
        first.OnSizeChange(1024, 768);
        check.Observe(Child);
        Assert.AreEqual(string.Format(UiText.DesktopSize, 1919, 1080, 2560, 1440), _log.Last().Message);
        current.OnSizeChange(2560, 1440);
        check.Observe(Child);
        Assert.AreEqual(LogLevel.Info, _log.Last().Level);
        Assert.HasCount(3, _log);
        Assert.HasCount(2, _warnings);
    }

    /// <summary>登录页曾报告过较小的尺寸，桌面就绪后仍要查询一次，避免给用户显示过时的差异。</summary>
    [TestMethod]
    public void ReadyDesktopSupersedesTheSignInScreen()
    {
        var display = new RemoteDesktopDisplay(new(2560, 1440), () => new Size(2560, 1440));
        display.OnSizeChange(1024, 768);
        display.OnLoginComplete();
        var check = new DesktopResolutionCheck(_ => display, (text, level) => _log.Add((text, level)), _warnings.Add);
        check.Observe(Child);
        Assert.AreEqual((string.Format(UiText.ChildResolutionVerified, display.Requested), LogLevel.Info), _log.Single());
        Assert.IsEmpty(_warnings);
    }

    /// <summary>连续查询失败后停止主动读取。迟来的远端尺寸仍能更新结果，不能把配置值当成实测。</summary>
    [TestMethod]
    public void MissingBoundsAreInconclusiveUntilTheRemoteReportsPixels()
    {
        int reads = 0;
        var display = new RemoteDesktopDisplay(new(1920, 1080), () =>
            ++reads == 1 ? throw new COMException() : null);
        display.OnSizeChange(1024, 768);
        display.OnLoginComplete();
        var check = new DesktopResolutionCheck(_ => display, (text, level) => _log.Add((text, level)), _warnings.Add);
        for (int i = 0; i < 100; i++) check.Observe(Child);
        Assert.AreEqual(3, reads);
        Assert.AreEqual((string.Format(UiText.ChildResolutionUnknown, display.Requested), LogLevel.Info), _log.Single());
        Assert.IsEmpty(_warnings);
        display.OnSizeChange(1600, 900);
        check.Observe(Child);
        Assert.HasCount(1, _warnings);
        Assert.AreEqual(3, reads);
    }

    /// <summary>查询期间发生重连时丢弃旧结果。新控件在调用返回前报告的像素值比旧边界更及时。</summary>
    [TestMethod]
    public void ReentrantReadCannotReportForAReplacedConnection()
    {
        RemoteDesktopDisplay? active = null;
        active = new(new(1920, 1080), () =>
        {
            active = new(new(1600, 900), () =>
            {
                active!.OnSizeChange(1600, 900);
                return new Size(800, 600);
            });
            return new Size(1024, 768);
        });
        var check = new DesktopResolutionCheck(_ => active, (text, level) => _log.Add((text, level)), _warnings.Add);
        check.Observe(Child);
        Assert.IsEmpty(_log);
        check.Observe(Child);
        Assert.AreEqual(LogLevel.Info, _log.Single().Level);
        Assert.IsEmpty(_warnings);
    }
}
