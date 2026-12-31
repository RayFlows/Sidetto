// 文件职责：共用 RDP 控件的属性读写、输入选项和一次性密码提交。连接目标与生命周期由各宿主分别管理。
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Sidetto.Windows.Interop;
using Sidetto.Windows.RemoteDesktop.Interop;

namespace Sidetto.Windows.RemoteDesktop;

internal static class RdpActiveX
{
    internal static readonly Guid ActiveXClassId = new("8B918B82-7985-4C24-89DF-C33AD2BBFBCD");
    internal static readonly Guid RdpEventsId = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");

    /// <summary>配置 Windows 的相对输入协商与坐标模式。旧版控件只提供后者，实际游戏兼容性由宿主试用判断。</summary>
    internal static void ConfigureRelativeMouse(object activeX, bool enabled, Action? changed = null)
    {
        try
        {
            object settings = Read(activeX, "AdvancedSettings9")
                ?? throw new InvalidOperationException(UiText.MouseSettingsMissing);
            object value = enabled;
            try
            {
                ((IMsRdpExtendedSettings)activeX).SetProperty("AllowRelativeMouseMode", ref value);
                // 下面的坐标模式可能单独失败。下次连接必须重新协商，不能把半生效的设置带给另一个账户。
                changed?.Invoke();
            }
            catch (COMException ex) when (ex.HResult is unchecked((int)0x80070057) or unchecked((int)0x80020006)
                or unchecked((int)0x80020003) or unchecked((int)0x80004001)
                or unchecked((int)0x8000FFFF))
            {
                // mstscax 10.0.22621 对未知扩展返回 E_UNEXPECTED。只容忍这个可选开关缺失，
                // 下方原生坐标模式仍须写入并核对，失败就停止连接。
            }
            if (enabled || Convert.ToBoolean(Read(settings, "RelativeMouseMode"),
                    CultureInfo.InvariantCulture))
            {
                SetComProperty(settings, "RelativeMouseMode", enabled);
                changed?.Invoke();
            }
            VerifyBooleanProperty(settings, "RelativeMouseMode", enabled);
        }
        catch (Exception ex) when (ex is TargetInvocationException or COMException or MissingMethodException
            or InvalidCastException or InvalidOperationException)
        {
            throw new InvalidOperationException(UiText.MouseRejected, UnwrapComException(ex));
        }
    }

    /// <summary>
    /// 解开反射调用包装异常，保留最内层 COM 错误诊断。
    /// </summary>
    /// <param name="exception">反射或 COM 调用抛出的异常。</param>
    /// <returns>最内层 COM/反射异常。</returns>
    internal static Exception UnwrapComException(Exception exception)
    {
        Exception current = exception;
        while (current is TargetInvocationException { InnerException: Exception innerException })
        {
            current = innerException;
        }

        return current;
    }

    /// <summary>为自适应预览请求放大能力，旧版控件仍可缩小。</summary>
    internal static void EnableZoom(object activeX)
    {
        // SmartSizing 默认只缩小。连接前允许超出原像素尺寸，窗口放大时由原生控件同步缩放画面与鼠标。
        // EnableZoom 为只写属性，只在 SmartSizing 开启时生效。1:1 模式仍然使用远端像素。
        object enableZoom = true;
        try { ((IMsRdpExtendedSettings)activeX).SetProperty("EnableZoom", ref enableZoom); }
        catch (COMException ex) when (ex.HResult is unchecked((int)0x80070057) or unchecked((int)0x80020006)
            or unchecked((int)0x80020003) or unchecked((int)0x80004001))
        {
            // 较旧的系统控件可能没有此属性，继续使用其支持的原生自适应缩小。
        }
    }

    /// <summary>复用控件时重新协商剪贴板。核对失败时停止连接，避免沿用上一次的共享设置。</summary>
    internal static void ConfigureClipboard(object activeX, bool enabled)
    {
        object settings = Read(activeX, "AdvancedSettings9")
            ?? throw new InvalidOperationException(UiText.RdpAdvanced);
        SetComProperty(settings, "RedirectClipboard", enabled);
        VerifyBooleanProperty(settings, "RedirectClipboard", enabled);
    }

    /// <summary>将受保护的密码短暂交给本次连接。即使 COM 写入失败，宿主仍会尝试重置密码。</summary>
    internal static void PutPassword(object activeX, SecureString password, ref bool passwordWasSet)
    {
        IntPtr passwordBstr = Marshal.SecureStringToBSTR(password);
        try
        {
            IMsRdpClientNonScriptable nonScriptable = (IMsRdpClientNonScriptable)activeX;

            // 标记必须先于 COM 调用，以便即使调用抛错也尝试清理 ActiveX 内部状态。
            passwordWasSet = true;
            nonScriptable.PutClearTextPassword(passwordBstr);
        }
        finally
        {
            Marshal.ZeroFreeBSTR(passwordBstr);
        }
    }

    /// <summary>
    /// 读取并核对 COM 整数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">COM 属性名称。</param>
    /// <param name="expectedValue">预期整数值。</param>
    internal static void VerifyIntegerProperty(object target, string propertyName, int expectedValue)
    {
        int actualValue = Convert.ToInt32(
            Read(target, propertyName),
            CultureInfo.InvariantCulture);

        if (actualValue != expectedValue)
        {
            throw new InvalidOperationException(
                string.Format(UiText.RdpValueMismatch, propertyName, actualValue, expectedValue));
        }
    }

    /// <summary>
    /// 读取并核对 COM 布尔属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">COM 属性名称。</param>
    /// <param name="expectedValue">预期布尔值。</param>
    internal static void VerifyBooleanProperty(object target, string propertyName, bool expectedValue)
    {
        bool actualValue = Convert.ToBoolean(
            Read(target, propertyName),
            CultureInfo.InvariantCulture);

        if (actualValue != expectedValue)
        {
            throw new InvalidOperationException(
                string.Format(UiText.RdpValueMismatch, propertyName, actualValue, expectedValue));
        }
    }

    /// <summary>
    /// 通过 COM IDispatch 读取一个无参数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">属性名称。</param>
    /// <returns>COM 属性值。</returns>
    internal static object? Read(object target, string propertyName)
    {
        return target.GetType().InvokeMember(
            propertyName,
            BindingFlags.GetProperty | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: null,
            modifiers: null,
            culture: CultureInfo.InvariantCulture,
            namedParameters: null);
    }

    /// <summary>
    /// 通过 COM IDispatch 设置一个无参数属性。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="propertyName">属性名称。</param>
    /// <param name="value">需要写入的属性值。</param>
    internal static void SetComProperty(object target, string propertyName, object value)
    {
        target.GetType().InvokeMember(
            propertyName,
            BindingFlags.SetProperty | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: [value],
            modifiers: null,
            culture: CultureInfo.InvariantCulture,
            namedParameters: null);
    }

    /// <summary>
    /// 通过 COM IDispatch 调用一个无参数方法。
    /// </summary>
    /// <param name="target">目标 COM 对象。</param>
    /// <param name="methodName">方法名称。</param>
    internal static void InvokeComMethod(object target, string methodName)
    {
        target.GetType().InvokeMember(
            methodName,
            BindingFlags.InvokeMethod | BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            target,
            args: null,
            modifiers: null,
            culture: CultureInfo.InvariantCulture,
            namedParameters: null);
    }
}
