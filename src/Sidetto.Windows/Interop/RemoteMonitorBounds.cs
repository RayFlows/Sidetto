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

    /// <summary>虚拟屏幕的原点可以为负数，空矩形和异常坐标都不能当成有效尺寸。</summary>
    internal static Size? Measure(int left, int top, int right, int bottom)
    {
        long width = (long)right - left, height = (long)bottom - top;
        return width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue
            ? new Size((int)width, (int)height) : null;
    }
}
