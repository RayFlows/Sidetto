// 文件职责：离屏移动独立连接窗，验证工作区、侧栏与原生窗口的相对位置，不请求连接。
using System.Runtime.InteropServices;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>同屏平移复用工作区但逐步判断侧栏能否外展；松开后按新的工作区重新判断。</summary>
    [STATestMethod]
    [TestCategory("OffscreenWindow")]
    [DataRow("Brass")]
    [DataRow("Paperclip")]
    [DataRow("Standard")]
    public void PreviewMoveTracksDrawerAcrossRightEdge(string entry)
    {
        using var root = new Panel { Size = new(850, 600) };
        using var form = Create(root);
        _ = form.Handle;
        var host = (PreviewHostWindow)Field(form, "_previewHost");
        var drawer = (Panel)Field(form, "_settingsDrawer");
        host.ShowInTaskbar = false;
        host.StartPosition = FormStartPosition.Manual;
        host.Location = SystemInformation.VirtualScreen.Location - new Size(6000, 4000);
        ShowWindow(host.Handle, 4); // SW_SHOWNOACTIVATE
        Assert.IsTrue(host.Visible);
        Assert.IsFalse(host.Bounds.IntersectsWith(SystemInformation.VirtualScreen));
        Point origin = host.Location;
        int reads = 0;
        Rectangle work = Rectangle.Inflate(host.Bounds, 2400, 200);
        Func<Rectangle, Rectangle> measure = _ => { reads++; return work; };
        typeof(ParchmentPreviewForm).GetProperty("SettingsWorkArea", Private)!.SetValue(form, measure);
        var preferences = (PreviewPreferences)Field(form, "_previewPreferences");
        Assert.IsTrue(preferences.SaveEntryStyle(Enum.Parse<SettingsEntryStyle>(entry)));
        Set(form, "_drawerOpen", true);
        form.PositionSettingsDrawer();
        var wing = form.DrawerWing!;
        Assert.IsTrue(wing.Visible);
        var start = wing.Location;
        work.Width = wing.Right - work.Left + 32;
        nint page = drawer.Handle;
        var attachments = AttachedWindows(host.Handle, wing.Handle);
        // 两组四角、侧栏、两枚铰链。标准入口位于标题栏内，另两种入口各有一个透明窗。
        Assert.HasCount(entry == "Standard" ? 11 : 12, attachments);
        reads = 0;
        SendMessage(host.Handle, 0x0231, 0, 0); // WM_ENTERSIZEMOVE
        for (int i = 1; i <= 32; i++)
        {
            var delta = new Size(i, i / 2);
            host.Location = origin + delta;
            Assert.AreEqual(start + delta, wing.Location);
            Assert.AreSame(wing, drawer.Parent);
            Assert.AreEqual(page, drawer.Handle);
            foreach (var (handle, bounds) in attachments)
            {
                Assert.IsTrue(GetWindowRect(handle, out var actual));
                Assert.AreEqual(bounds.TopLeft + delta, actual.TopLeft);
                Assert.AreEqual(bounds.BottomRight + delta, actual.BottomRight);
            }
        }
        Assert.AreEqual(1, reads);
        host.Location = origin + new Size(33, 0);
        Assert.IsFalse(wing.Visible);
        Assert.IsTrue(drawer.Visible);
        Assert.AreSame(host, drawer.FindForm());
        host.Location = origin;
        Assert.IsTrue(wing.Visible);
        Assert.AreSame(wing, drawer.Parent);
        Assert.AreEqual(1, reads);
        work.Width = host.Right - work.Left;
        SendMessage(host.Handle, 0x0232, 0, 0); // WM_EXITSIZEMOVE
        Assert.IsFalse(wing.Visible);
        Assert.AreSame(host, drawer.FindForm());
        Assert.IsEmpty(_requests);
        host.Hide();
    }

    /// <summary>只读取本测试线程内归连接窗或侧栏所有的可见窗口，按真实屏幕坐标验证同步移动。</summary>
    private static Dictionary<nint, CornerBounds> AttachedWindows(nint host, nint wing)
    {
        var result = new Dictionary<nint, CornerBounds>();
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            nint owner = GetWindow(window, 4); // GW_OWNER
            if ((owner == host || owner == wing) && IsWindowVisible(window) && GetWindowRect(window, out var bounds))
                result.Add(window, bounds);
            return true;
        }, 0);
        return result;
    }

    private delegate bool VisitWindow(nint window, nint data);

    /// <summary>读取当前测试线程的原生编号。</summary>
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    /// <summary>枚举当前线程的顶层窗口。</summary>
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, VisitWindow visit, nint data);
    /// <summary>查找附属窗口的所有者。</summary>
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    /// <summary>排除尚未显示的装饰。</summary>
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);

    /// <summary>在屏幕外显示测试窗，不切换前台窗口。</summary>
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    /// <summary>只向当前线程的测试窗发送进入及离开移动循环的通知。</summary>
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
