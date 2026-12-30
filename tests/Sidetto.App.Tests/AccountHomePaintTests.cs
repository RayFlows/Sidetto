// 文件职责：在离屏窗口上验证账户设置页空闲、平移和内容刷新时的真实绘制行为。
namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>只承载真实首页纸面，排除铜框、原生预览和会话轮询的影响。</summary>
    private sealed class PaintHost : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    /// <summary>离屏控件可能被完全裁切，直接统计 Windows 发给滚动页的绘制消息。</summary>
    private sealed class PagePaintCounter : NativeWindow, IDisposable
    {
        internal int Count { get; private set; }

        /// <summary>仅观察当前页的句柄，所有消息照常交还原控件。</summary>
        internal PagePaintCounter(Control page) => AssignHandle(page.Handle);

        /// <summary>计入主动刷新以及父窗口合成引起的重画。</summary>
        protected override void WndProc(ref Message message)
        {
            const int wmPaint = 0x000F;
            if (message.Msg == wmPaint) Count++;
            base.WndProc(ref message);
        }

        /// <summary>在测试窗口关闭之前解除挂接。</summary>
        public void Dispose() => ReleaseHandle();
    }

    /// <summary>滚动区出现后，处理绘制消息应能收敛；移动窗口不需要重画正文，主动刷新仍应生效。</summary>
    [STATestMethod]
    [TestCategory("OffscreenWindow")]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void AccountPageSettlesBeforeAndDuringMove(bool login, bool parchment)
    {
        if (parchment) Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        using var root = new Panel { Size = new(850, 600) };
        using var controller = Create(root);
        using var window = new PaintHost
        {
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Location = SystemInformation.VirtualScreen.Location - new Size(2000, 1500),
            ClientSize = root.Size
        };
        var paper = All(root).OfType<PaperSurface>().Single();
        window.Controls.Add(paper);
        window.Show();
        Assert.IsFalse(SystemInformation.VirtualScreen.IntersectsWith(window.Bounds));
        Button(paper, "Sidetto-Admin").PerformClick();
        Button(paper, UiText.HomeSettings).PerformClick();
        if (login) Button(paper, UiText.HomeLogin).PerformClick();
        var page = All(paper).OfType<PaperScrollPage>().Single(p => p.Visible);
        page.RestorePosition(page.CapturePosition() with { Y = 20 });
        var position = page.CapturePosition();
        Assert.IsGreaterThan(0, position.Y);
        window.Update();
        window.Update();

        using var paints = new PagePaintCounter(page);
        for (int i = 0; i < 6; i++) window.Update();
        int idle = paints.Count;
        for (int i = 0; i < 6; i++)
        {
            window.Location += new Size(2, 1);
            window.Update();
        }
        int total = paints.Count;
        Assert.IsLessThanOrEqualTo(1, total, $"静止重画 {idle} 次，平移重画 {total - idle} 次。");
        Assert.AreEqual(position, page.CapturePosition());
        page.Invalidate();
        page.Update();
        Assert.IsGreaterThan(total, paints.Count);
    }
}
