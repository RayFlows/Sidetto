// 文件职责：原生子会话的独立铜框窗口。只承载画面和设置，共用主页的连接、命令与校验。
namespace Sidetto.App;

internal sealed class PreviewHostWindow : BronzeFramedForm
{
    private bool _exiting;
    protected override ParchmentPreviewForm Controller { get; }
    internal ParchmentPreviewForm Home => Controller;

    /// <summary>与首页分别记忆尺寸。无 owner 关系，最小化首页不会隐藏预览。</summary>
    internal PreviewHostWindow(ParchmentPreviewForm home)
    {
        Controller = home;
        Program.ApplyIdentity(this);
        BackColor = BronzeWindowFrame.OuterInk;
        Size = home.Size;
        MinimumSize = home.MinimumSize;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = ResizeRedraw = true;
        BuildWindowFrame();
    }

    /// <summary>工作区只挂载一次，关闭、重新进入和切换观看均保留原来的原生句柄。</summary>
    internal void Mount(Panel surface)
    {
        FrameContent = surface;
        Controls.Add(surface);
    }

    /// <summary>系统菜单沿用主窗口的连接命令，不重复注册热键。</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Controller.InstallSessionMenu(Handle);
        ConfigureFrameCompositor();
        UpdateFrameGeometry();
    }

    /// <summary>把鼠标输入和标题栏命令交回同一套处理逻辑。</summary>
    protected override void WndProc(ref Message message)
    {
        if (Controller != null && Controller.HandleSessionMessage(this, ref message)) return;
        base.WndProc(ref message);
    }

    /// <summary>只有预览设置使用本窗口的 Esc。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        Controller.HandlePreviewKey(keyData) || base.ProcessCmdKey(ref msg, keyData);

    /// <summary>只关画面时继续保持连接；退出整个应用才释放宿主。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Controller.CloseSessionView();
        }
        base.OnFormClosing(e);
    }

    /// <summary>主窗口已完成退出确认，预览不再单独询问。</summary>
    internal void CloseFromOwner()
    {
        _exiting = true;
        Close();
    }
}
