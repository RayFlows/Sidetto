// 文件职责：单独管理连接画面的显示意图。窗口最小化由宿主处理，隐藏不代表断开连接。
namespace Sidetto.App;

internal enum SessionSurface { Idle, Waiting, Desktop, SignIn, Reconnecting }

internal sealed class SessionWindowPresenter(Action show, Action hide)
{
    private bool _dismissed;
    internal bool Showing { get; private set; }

    /// <summary>轮询、短暂核验失败和自动恢复都不能撤销用户隐藏的选择。登录和解锁需保留可输入的窗口。</summary>
    internal void Present(SessionSurface surface)
    {
        if (surface is SessionSurface.Idle or SessionSurface.SignIn) _dismissed = false;
        SetVisible(!_dismissed && surface is SessionSurface.Desktop or SessionSurface.SignIn or SessionSurface.Reconnecting);
    }

    /// <summary>用户从首页明确进入已有桌面时，复用宿主和原生句柄。</summary>
    internal void Resume()
    {
        _dismissed = false;
        SetVisible(true);
    }

    /// <summary>仅响应实际显示的窗口，不能把上一次迟到的关闭记到下一次连接。</summary>
    internal void Dismiss()
    {
        if (!Showing) return;
        _dismissed = true;
        SetVisible(false);
    }

    /// <summary>显示和隐藏过程中会同步派发焦点消息，先公布新状态，避免输入组件重复启动。</summary>
    private void SetVisible(bool visible)
    {
        if (Showing == visible) return;
        Showing = visible;
        try
        {
            if (visible) show();
            else hide();
        }
        catch
        {
            Showing = !visible;
            _dismissed = false;
            throw;
        }
    }
}
