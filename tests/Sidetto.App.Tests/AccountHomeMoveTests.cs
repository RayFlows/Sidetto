// 文件职责：在屏幕外连续移动带真实设置页的铜框，检查工作区读取、页面布局和输入状态。
using System.Runtime.InteropServices;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>只显示测试铜框。沿用正式首页的命令及控件，不触发主窗的启动检查和原生预览。</summary>
    private sealed class MovingHome(IFrameCommands commands) : BronzeFramedForm
    {
        protected override IFrameCommands Controller => commands;
        internal override bool IsHomeFrame => true;
        protected override bool ShowWithoutActivation => true;
        internal int Reads { get; private set; }
        internal int WorkHeight = 640;

        /// <summary>用可控的小屏工作区模拟拖动时同一块屏幕上任务栏高度的变化。</summary>
        protected override Rectangle FrameWorkArea
        {
            get
            {
                Reads++;
                return new Rectangle(0, 0, 850, WorkHeight);
            }
        }

        /// <summary>只移动本测试的离屏窗口，不移动系统指针或接管用户输入。</summary>
        internal void ShowPage(Panel panel)
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(SystemInformation.VirtualScreen.Left - 2000, SystemInformation.VirtualScreen.Top - 1500);
            BuildWindowFrame();
            FrameContent = panel;
            panel.Dock = DockStyle.Fill;
            Controls.Add(panel);
            Show();
        }

        /// <summary>与正式首页相同，创建句柄后设置原生圆角和内容裁切。</summary>
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateFrameGeometry();
        }

        /// <summary>将位置和拖动消息发送到与正式窗口相同的窗框处理逻辑。</summary>
        protected override void WndProc(ref Message message)
        {
            if (!HandleWindowFrameMessage(ref message)) base.WndProc(ref message);
        }

        /// <summary>模拟进入和退出系统标题栏移动循环。</summary>
        internal void MoveLoop(bool enter)
        {
            Message message = Message.Create(Handle, enter ? 0x0231 : 0x0232, 0, 0);
            WndProc(ref message);
        }

        /// <summary>模拟拖动时切换到其他窗口。</summary>
        internal void Interrupt() => OnDeactivate(EventArgs.Empty);
    }

    /// <summary>两个问题页在同屏平移时各读取一次工作区，不重排或重建页面，结束和失焦都核对最终尺寸。</summary>
    [STATestMethod]
    [TestCategory("OffscreenWindow")]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void SameMonitorHomeMovePreservesSettingsPage(bool login, bool parchment)
    {
        if (parchment) Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        using var root = new Panel { Size = new(850, 600) };
        using var controller = Create(root);
        using var window = new MovingHome(controller);
        window.ShowPage(root);
        Assert.IsFalse(SystemInformation.VirtualScreen.IntersectsWith(window.Bounds));
        Button(root, "Sidetto-Admin").PerformClick();
        Button(root, UiText.HomeSettings).PerformClick();
        if (login) Button(root, UiText.HomeLogin).PerformClick();
        var page = All(root).OfType<PaperScrollPage>().Single(p => p.Visible);
        Assert.AreEqual(login, page is InlineCredentialEditor);
        var field = All(page).OfType<TextBox>().SingleOrDefault(box => box.AccessibleName == UiText.AccountPassword);
        if (login)
        {
            Assert.IsNotNull(field);
            field.Text = "test";
        }
        page.RestorePosition(page.CapturePosition() with { Y = 40 });
        var position = page.CapturePosition();
        var handle = page.Handle;
        int layouts = 0, before = window.Reads;
        page.Layout += (_, _) => layouts++;
        window.MoveLoop(true);
        Assert.IsTrue(window.MovingFrame);
        for (int i = 0; i < 32; i++) window.Location += new Size(2, 1);
        Assert.IsFalse(SystemInformation.VirtualScreen.IntersectsWith(window.Bounds));
        Assert.AreEqual(1, window.Reads - before);
        Assert.AreEqual(0, layouts);
        Assert.AreEqual(position, page.CapturePosition());
        Assert.AreEqual(handle, page.Handle);
        if (login) Assert.AreEqual(4, field!.TextLength);
        window.WorkHeight -= 40;
        if (login) window.Interrupt();
        else window.MoveLoop(false);
        Assert.IsFalse(window.MovingFrame);
        Assert.AreEqual(window.WorkHeight, window.Height);
        Assert.AreEqual(window.Size, window.MaximumSize);
        Assert.AreEqual(window.Size, window.MinimumSize);
        Assert.IsEmpty(_requests);
    }

    /// <summary>首次显示和隐藏后需单独放置角窗。纯平移时检查四个真实 HWND 同时到达新位置，反向拖回后缓存也同步。</summary>
    [STATestMethod]
    [TestCategory("OffscreenWindow")]
    public void CornerWindowsFollowMovesInBothDirections()
    {
        using var owner = new Form { ShowInTaskbar = false };
        using var pixels = new Bitmap(6, 6);
        using var a = new BronzeCornerEdges.CornerWindow(owner.Handle, pixels);
        using var b = new BronzeCornerEdges.CornerWindow(owner.Handle, pixels);
        using var c = new BronzeCornerEdges.CornerWindow(owner.Handle, pixels);
        using var d = new BronzeCornerEdges.CornerWindow(owner.Handle, pixels);
        BronzeCornerEdges.CornerWindow[] corners = [a, b, c, d];
        // 副屏可能在主屏左上方；从整个虚拟桌面的边界向外留出平移和角窗的空间。
        var screen = SystemInformation.VirtualScreen;
        var start = screen.Location - new Size(240, 180);
        Point[] origin = [start, start + new Size(100, 0), start + new Size(0, 100), start + new Size(100, 100)];
        var moved = origin.Select(point => point + new Size(-23, 11)).ToArray();
        foreach (var point in origin.Concat(moved))
            Assert.IsFalse(screen.IntersectsWith(new Rectangle(point, pixels.Size)));
        var move = new FrameMoveBatch();
        for (int i = 0; i < corners.Length; i++) corners[i].Place(origin[i], true, move);
        foreach (var positions in new[] { moved, origin })
        {
            for (int i = 0; i < corners.Length; i++) corners[i].Place(positions[i], true, move);
            Assert.IsTrue(GetWindowRect(a.Handle, out var previous));
            Assert.AreNotEqual(positions[0], previous.TopLeft);
            Assert.IsTrue(move.Apply());
            for (int i = 0; i < corners.Length; i++)
            {
                Assert.IsTrue(GetWindowRect(corners[i].Handle, out var bounds));
                Assert.AreEqual(positions[i], bounds.TopLeft);
                Assert.AreEqual(positions[i] + pixels.Size, bounds.BottomRight);
            }
        }
        a.Place(Point.Empty, false, move);
        a.Place(moved[0], true, move);
        Assert.IsTrue(GetWindowRect(a.Handle, out var restored));
        Assert.AreEqual(moved[0], restored.TopLeft);
    }

    /// <summary>Win32 RECT 的后两个值是右下角坐标。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CornerBounds
    {
        public Point TopLeft, BottomRight;
    }

    /// <summary>读取本次测试角窗在屏幕上的位置和范围。</summary>
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out CornerBounds bounds);
}
