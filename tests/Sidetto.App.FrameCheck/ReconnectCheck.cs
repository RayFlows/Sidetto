/*
 * 文件职责：模拟远控恢复期间的进度、取消和重连。只切换本机测试窗口。
 */
using System.Runtime.InteropServices;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.FrameCheck;

internal static class ReconnectCheck
{
    /// <summary>复现临时断开、协商、等待核验和接回画面。即使首页只出现一帧也会触发可见性事件。</summary>
    internal static int CheckSurface(string image)
    {
        string id = $"Sidetto.FrameCheck.{Guid.NewGuid():N}";
        string key = $@"Software\Sidetto.FrameCheck\{id}";
        using var client = new System.Net.Http.HttpClient();
        using var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(id), Path.GetDirectoryName(image),
            pollSessions: false, sessionInspector: new Program.FirstUseSessions(), settingsKey: key,
            updateFeed: new ReleaseUpdateFeed(client, "1.0.0", null))
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, Size = new Size(960, 640),
            SettingsWorkArea = Program.RightEdge
        };
        window.Disposed += (_, _) => Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(key, false);
        window.Show();
        // Shown 会再读取一次真实控件的未连接状态，等它执行完才开始模拟。
        Program.Settle();
        var preview = Descendants(window).OfType<ChildSessionPreviewPanel>().Single();
        var home = Descendants(window).OfType<PaperSurface>().Single();
        window.SwitchMainView(RdpPreviewConnectionState.Connecting, new("正在检查 UU 远程"));
        if (!home.Visible) throw new InvalidOperationException("首次连接时意外离开首页。");
        ConnectedResizeCheck.ShowPreview(window, preview);
        int visits = 0;
        home.VisibleChanged += (_, _) => { if (home.Visible) visits++; };
        foreach (var initial in new[] { PreviewProgress.RestoreUu, PreviewProgress.RestoreToDesk })
        {
            SendMessageW(window.Handle, 0x0112, 0x1200, 0);
            Program.Settle();
            string app = initial == PreviewProgress.RestoreUu ? "UU 远程" : "ToDesk";
            string source = initial == PreviewProgress.RestoreUu ? "uu" : "todesk";
            if (initial == PreviewProgress.RestoreToDesk) window.Size = window.MinimumSize;
            Show(RdpPreviewConnectionState.Disconnected, PreviewProgress.PrepareRemote(app));
            using (var preparing = Capture(window))
            {
                preparing.Save(Path.ChangeExtension(image, $"{source}.prepare.png"));
            }
            Show(RdpPreviewConnectionState.Disconnected, initial);
            var surface = Descendants(window).OfType<ReconnectSurface>().Single();
            Program.Settle();
            var cancel = surface.Controls.OfType<Button>().Single();
            int index = surface.Parent!.Controls.GetChildIndex(surface);
            if (surface.Bounds != preview.Bounds || index != 0 || !cancel.Visible || !cancel.Enabled || cancel.Text != "取消重连")
                throw new InvalidOperationException($"重连页 {surface.Bounds}，预览 {preview.Bounds}，层级 {index}，" +
                    $"取消按钮 {cancel.Visible}/{cancel.Enabled}，首页 {home.Visible}，状态 {window.Text}。");
            foreach (Control row in surface.Controls)
                if (!surface.ClientRectangle.Contains(row.Bounds) || Math.Abs(row.Left + row.Right - surface.Width) > 1 ||
                    surface.Controls.Cast<Control>().Any(other => other != row && row.Bounds.IntersectsWith(other.Bounds)))
                    throw new InvalidOperationException($"重连界面排版异常：{row.Text} {row.Bounds}");
            using var bitmap = Capture(window);
            var origin = window.PointToClient(surface.PointToScreen(Point.Empty));
            int wheelCenter = origin.Y + surface.Controls.OfType<Label>().Min(l => l.Top) - surface.LogicalToDeviceUnits(50);
            if (bitmap.GetPixel(origin.X + surface.Width / 2, wheelCenter).ToArgb() == surface.BackColor.ToArgb())
                throw new InvalidOperationException("重连齿轮没有显示在标题上方。");
            if (bitmap.GetPixel(origin.X + 10, origin.Y + 10).ToArgb() != surface.BackColor.ToArgb() ||
                bitmap.GetPixel(origin.X + cancel.Left + 10, origin.Y + cancel.Top + cancel.Height / 2).ToArgb() == surface.BackColor.ToArgb())
                throw new InvalidOperationException("预览区未显示重连底色或取消按钮。");
            bitmap.Save(initial == PreviewProgress.RestoreUu ? image : Path.ChangeExtension(image, "todesk.png"));
            if (initial == PreviewProgress.RestoreToDesk)
            {
                SendMessageW(window.Handle, 0x0112, 0x1200, 0);
                Program.Settle();
                Show(RdpPreviewConnectionState.Disconnected, initial);
                var tab = Descendants(window).OfType<DrawerCollapseTab>().Single();
                if (!tab.Visible || surface.Controls.Cast<Control>().Any(row => row.Right > tab.Left) ||
                    Math.Abs(cancel.Left + cancel.Right - tab.Left - tab.Width / 2) > 1)
                    throw new InvalidOperationException("小窗口重新展开侧栏后，进度或取消按钮被遮挡。");
                using var drawer = Capture(window);
                drawer.Save(Path.ChangeExtension(image, "drawer.png"));
                Show(RdpPreviewConnectionState.Connecting, PreviewProgress.ResumeRemote("ToDesk", false));
                using var unconfirmed = Capture(window);
                unconfirmed.Save(Path.ChangeExtension(image, "todesk.timeout.png"));
                tab.PerformClick();
                Program.Settle();
                if (Math.Abs(cancel.Left + cancel.Right - surface.Width) > 1)
                    throw new InvalidOperationException("收起侧栏后进度没有回到窗口中间。");
            }
            var resume = PreviewProgress.ResumeRemote(app, true);
            Show(RdpPreviewConnectionState.Connecting, resume);
            using var resuming = Capture(window);
            resuming.Save(Path.ChangeExtension(image, $"{source}.resume.png"));
            Show(RdpPreviewConnectionState.Connected, resume);
            if (!surface.Visible || surface.AccessibleName != resume.Status || preview.PreviewControl.Enabled ||
                !surface.Controls.OfType<Label>().Any(l => l.Text == resume.ReconnectDetail))
                throw new InvalidOperationException("等待核验时丢失进度或提前开放了预览。");
            preview.SetPreviewState(RdpPreviewConnectionState.Connected, true, true, true);
            window.UpdateHeaderStatus(RdpPreviewConnectionState.Connected, new Sidetto.Core.Sessions.SessionId(2));
            window.SwitchMainView(RdpPreviewConnectionState.Connected, resume);
            if (visits != 0 || surface.Visible || !preview.PreviewControl.Enabled)
                throw new InvalidOperationException("重连过程中闪回首页，或已核验画面仍被遮挡。");
        }
        Show(RdpPreviewConnectionState.Disconnected, PreviewProgress.RestoreUu);
        window.UpdateHeaderStatus(RdpPreviewConnectionState.Disconnected, null);
        window.SwitchMainView(RdpPreviewConnectionState.Disconnected);
        if (!home.Visible || visits != 1 || Descendants(window).OfType<ReconnectSurface>().Single().Visible ||
            !window.Text.Contains("自动重连失败"))
            throw new InvalidOperationException("重连失败后没有回到首页并显示原因。");
        return 0;

        void Show(RdpPreviewConnectionState state, PreviewProgress progress)
        {
            preview.SetPreviewState(state, true, true, false);
            window.SwitchMainView(state, progress);
        }
    }

    /// <summary>按原生窗口层级读取本次验收窗口，避免 ActiveX 在 DrawToBitmap 中反过来覆盖重连页。</summary>
    private static Bitmap Capture(Form window)
    {
        window.Refresh();
        var image = new Bitmap(window.Width, window.Height);
        using var graphics = Graphics.FromImage(image);
        nint dc = graphics.GetHdc();
        try
        {
            if (!PrintWindow(window.Handle, dc, 3)) throw new InvalidOperationException("无法读取验收窗口。");
        }
        finally { graphics.ReleaseHdc(dc); }
        return image;
    }

    /// <summary>只请求测试窗的完整客户区。</summary>
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);

    /// <summary>递归枚举验收窗口中真实的控件和按钮。</summary>
    private static IEnumerable<Control> Descendants(Control control) =>
        control.Controls.Cast<Control>().SelectMany(Descendants).Prepend(control);

    /// <summary>向本测试拥有的窗口发送设置菜单命令。</summary>
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint window, int message, nint w, nint l);
}
