/*
 * 文件职责：在主桌面显示一次 UU 恢复提醒，保留主窗的操作和后台检查。
 * 只有用户点击立即恢复时才提交请求。超时、关闭和稍后处理都保留当前连接。
 */
namespace Sidetto.App;

internal sealed class RemoteReminder : PaperDialog
{
    private readonly System.Windows.Forms.Timer _idle = new() { Interval = 1000 };
    private readonly CheckBox _hide = new() { Text = UiText.DontAsk, AutoSize = true, FlatStyle = FlatStyle.Flat,
        Margin = new Padding(0, 12, 0, 0), Cursor = Cursors.Hand };
    private int _seconds;
    internal bool Restore { get; private set; }
    internal bool Suppress => _hide.Checked;

    /// <summary>让主窗口保持可用，键盘焦点仍交给原来正在操作的程序。</summary>
    internal RemoteReminder() : base(Program.DisplayName, UiText.RestoreUuTitle,
        UiText.RestoreUuBody)
    {
        StartPosition = FormStartPosition.Manual;
        AddOptions(_hide);
        AddAction(UiText.RestoreNow, DialogResult.None, true).Click += (_, _) => { Restore = true; Close(); };
        var later = AddAction(UiText.RemindLater, DialogResult.None);
        later.Click += (_, _) => Close();
        AcceptButton = CancelButton = later;
        ActiveControl = later;
        _idle.Tick += (_, _) =>
        {
            if (Bounds.Contains(MousePosition) || ContainsFocus) _seconds = 0;
            else if (++_seconds >= 15) Close();
        };
        Disposed += (_, _) => _idle.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    /// <summary>按主窗居中，外展侧页和其他屏幕的工作区不参与计算。</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Owner is { } host)
            Location = new Point(host.Left + (host.Width - Width) / 2, host.Top + (host.Height - Height) / 2);
        _idle.Start();
    }
}
