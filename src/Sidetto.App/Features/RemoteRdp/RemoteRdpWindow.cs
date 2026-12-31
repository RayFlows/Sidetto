// 文件职责：为每次远程连接提供独立、可缩放的 Windows 窗口。关闭按钮只发出本窗口的断开请求。
using System.Security;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class RemoteRdpWindow : Form, IRemoteRdpWindow
{
    private readonly RemoteRdpPreviewControl _preview = new();
    private readonly Label _status = new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        UseMnemonic = false,
        ForeColor = PaperFieldSurface.Ink
    };
    private readonly PaperCommandButton _disconnect = PaperCommandButton.DialogAction(UiText.Disconnect);

    public event Action<IRemoteRdpWindow, RdpPreviewNotice>? Notice;
    public event Action? CloseRequested;
    public bool AuthenticationWarning => _preview.AuthenticationWarning;
    public bool? ClipboardEnabled => _preview.ReadClipboardSetting();

    /// <summary>从连接到释放始终保留同一原生宿主。独立窗口不随首页的切页或最小化而隐藏。</summary>
    internal RemoteRdpWindow(Font font)
    {
        Program.ApplyIdentity(this);
        Font = font;
        StartPosition = FormStartPosition.CenterScreen;
        Size work = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        MinimumSize = new(Math.Min(work.Width, LogicalToDeviceUnits(480)), Math.Min(work.Height, LogicalToDeviceUnits(320)));
        Size = new(Math.Min(work.Width, LogicalToDeviceUnits(1280)), Math.Min(work.Height, LogicalToDeviceUnits(800)));

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = PaperFieldSurface.Paper,
            Padding = DrawerMetrics.Space(this, 10, 4, 10, 4)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(_status, 0, 0);
        bar.Controls.Add(_disconnect, 1, 0);
        _disconnect.Click += (_, _) => CloseRequested?.Invoke();

        var viewport = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
        viewport.Controls.Add(_preview);
        viewport.Layout += (_, _) =>
        {
            var size = RemoteRdpPreviewControl.Resolution;
            if (viewport.ClientSize.Width > 0 && viewport.ClientSize.Height > 0)
                _preview.Bounds = PreviewViewport.Calculate(viewport.ClientSize.Width, viewport.ClientSize.Height, size.Width, size.Height);
        };
        Controls.AddRange([viewport, bar]);
        _preview.Notice += notice => Notice?.Invoke(this, notice);
    }

    /// <summary>先显示窗口让系统能呈现登录和证书提示，再把本次连接交给控件。</summary>
    public void Connect(RemoteRdpProfile profile, SecureString password)
    {
        Text = $"{profile.Server} · {UiText.RemoteRdpTitle} · {Program.DisplayName}";
        Show();
        _preview.Connect(profile, password);
        _preview.Focus();
    }

    /// <summary>请求断开当前连接，完成前不重复发送请求。</summary>
    public void Disconnect()
    {
        _disconnect.Enabled = false;
        _preview.Disconnect();
    }

    /// <summary>按用户请求将原来的远程桌面带回前台。</summary>
    public void ShowDesktop()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        _preview.Focus();
    }

    /// <summary>登录过程中也显示具体提示，避免用户需要切回首页才能看到原因。</summary>
    public void Present(RemoteRdpStatus status)
    {
        _status.ForeColor = status.Error ? Color.FromArgb(137, 65, 52) : PaperFieldSurface.Ink;
        _status.Text = status.Message;
    }

    /// <summary>标题栏关闭与工具栏断开共用同一路径。控制器会在断开确认或超时后释放窗口。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && CloseRequested != null)
        {
            e.Cancel = true;
            CloseRequested();
        }
        base.OnFormClosing(e);
    }
}
