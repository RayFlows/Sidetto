// 文件职责：在系统平移铜框时，同步提交已经显示的角窗、侧栏、铰链和设置入口。
using System.Runtime.InteropServices;

namespace Sidetto.App;

internal sealed class FrameMoveBatch
{
    private readonly List<(IWin32Window Window, Point Origin)> _moves = new(12);

    /// <summary>只接收位置变化。显隐、层级、形状和大小仍由所属控件立即处理。</summary>
    internal void Add(IWin32Window window, Point origin) => _moves.Add((window, origin));

    /// <summary>提交成功后同步透明窗的位置缓存。系统拒绝批处理时改用原有的单窗定位。</summary>
    internal bool Apply()
    {
        if (_moves.Count == 0) return true;
        bool ok = TryMoveTogether();
        foreach (var (window, origin) in _moves)
        {
            if (window is BronzeCornerEdges.CornerWindow trim)
            {
                if (ok) trim.MovedTo(origin);
                else trim.Place(origin, true);
            }
            else if (!ok && window is Form { IsHandleCreated: true } form) form.Location = origin;
        }
        _moves.Clear();
        return ok;
    }

    /// <summary>所有附属窗均为桌面上的顶层窗口，平移时保留各自的层级和焦点。</summary>
    private bool TryMoveTogether()
    {
        nint batch = BeginDeferWindowPos(_moves.Count);
        if (batch == 0) return false;
        const uint noSize = 1, noZOrder = 4, noActivate = 16;
        foreach (var (window, origin) in _moves)
        {
            batch = DeferWindowPos(batch, window.Handle, 0, origin.X, origin.Y, 0, 0, noSize | noZOrder | noActivate);
            // DeferWindowPos 失败时系统已销毁批次，不能再调用 EndDeferWindowPos。
            if (batch == 0) return false;
        }
        return EndDeferWindowPos(batch);
    }

    /// <summary>为同一次平移开始批处理。</summary>
    [DllImport("user32.dll")] private static extern nint BeginDeferWindowPos(int count);
    /// <summary>加入附属窗的新坐标，返回后续操作使用的批次句柄。</summary>
    [DllImport("user32.dll")] private static extern nint DeferWindowPos(nint batch, nint window, nint after,
        int x, int y, int width, int height, uint flags);
    /// <summary>让系统同时更新本批次所有附属窗。</summary>
    [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(nint batch);
}
