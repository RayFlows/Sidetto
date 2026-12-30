// 文件职责：通过 RDP 控件的只读接口取得远端显示器边界，不读取主桌面或预览窗口的大小。
using System.Drawing;
using System.Runtime.InteropServices;

namespace Sidetto.Windows.Interop;

internal static class RemoteMonitorBounds
{
    // mstscax.dll 类型库：IMsRdpClientNonScriptable5 继承 IUnknown，包含继承方法在内从 0 起计数。
    private static readonly Guid InterfaceId = new("4F6996D5-D7B1-412C-B0FF-063718566907");
    private const int BoundingBoxSlot = 56;

    /// <summary>读取远端虚拟屏幕的四条边。原生 LONG 在 Windows x64 上仍为 32 位。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetRemoteMonitorsBoundingBox(nint self, out int left, out int top, out int right, out int bottom);

    /// <summary>只在控件所属的 STA 线程读取。接口不可用或还没有远端显示器时，不用请求值代替。</summary>
    internal static Size? Read(object control)
    {
        nint unknown = Marshal.GetIUnknownForObject(control);
        try
        {
            if (Marshal.QueryInterface(unknown, in InterfaceId, out nint monitors) != 0) return null;
            try
            {
                nint method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(monitors), BoundingBoxSlot * IntPtr.Size);
                var read = Marshal.GetDelegateForFunctionPointer<GetRemoteMonitorsBoundingBox>(method);
                return read(monitors, out int left, out int top, out int right, out int bottom) == 0
                    ? Measure(left, top, right, bottom) : null;
            }
            finally { Marshal.Release(monitors); }
        }
        finally { Marshal.Release(unknown); }
    }

    /// <summary>将包含右下角像素的 RDP 显示器边界换算为尺寸。虚拟屏幕的原点可以为负数。</summary>
    internal static Size? Measure(int left, int top, int right, int bottom)
    {
        // 守住未就绪的全零或退化边界。RDP 的 TS_MONITOR_DEF 与 Win32 RECT 不同，末列和末行也在屏幕内。
        if (right <= left || bottom <= top) return null;
        long width = (long)right - left + 1, height = (long)bottom - top + 1;
        return width <= int.MaxValue && height <= int.MaxValue
            ? new Size((int)width, (int)height) : null;
    }
}
