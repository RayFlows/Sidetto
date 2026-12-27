/*
 * 文件名称：DrawerMetrics.cs
 * 文件职责：按首页或抽屉指定的布局密度，将设置行高和间距换算为当前显示器上的实际尺寸。
 * 生命周期：首次显示、动态建立凭据页、跨屏及字号变化时，均从原始设计值重新计算。
 */
namespace Sidetto.App;

/// <summary>首页设置行留出更多上下间距，预览抽屉和独立对话框沿用紧凑行高。</summary>
internal enum SettingsDensity { Compact, Comfortable }

/// <summary>由设置分组提供行高偏好。独立更新器复用尺寸计算，不需要引用主程序的设置控件。</summary>
internal interface ISettingsRowHost
{
    SettingsDensity Density { get; }
}

internal static class DrawerMetrics
{
    /// <summary>立即应用尺寸，并在取得实际窗口句柄或显示环境改变后重新测量。</summary>
    internal static void Bind(Control owner, Action measure)
    {
        owner.HandleCreated += (_, _) => measure();
        owner.DpiChangedAfterParent += (_, _) => measure();
        owner.FontChanged += (_, _) => measure();
        measure();
    }

    /// <summary>行和分组都可以换宿主；同一组设置从首页搬到抽屉时，即使宽度不变也要重新量高。</summary>
    internal static void BindRow(Control row, Action measure)
    {
        SettingsDensity density = SettingsDensity.Compact;
        Control? group = null;
        row.ParentChanged += (_, _) =>
        {
            if (group != null) group.ParentChanged -= RefreshDensity;
            group = row.Parent;
            if (group != null) group.ParentChanged += RefreshDensity;
            RefreshDensity(null, EventArgs.Empty);
        };
        row.Disposed += (_, _) =>
        {
            if (group != null) group.ParentChanged -= RefreshDensity;
        };
        row.VisibleChanged += RefreshDensity;
        Bind(row, () =>
        {
            density = RowDensity(row);
            measure();
        });

        void RefreshDensity(object? sender, EventArgs args)
        {
            if (row.Disposing || row.IsDisposed || group?.Parent == null) return;
            SettingsDensity next = RowDensity(row);
            if (next == density) return;
            density = next;
            measure();
        }
    }

    /// <summary>只有设置列表中的整行继承宿主密度，行内说明按钮等小控件保留自身尺寸。</summary>
    private static SettingsDensity RowDensity(Control row) =>
        row.Parent is ISettingsRowHost group ? group.Density : SettingsDensity.Compact;

    /// <summary>为文字与编辑器保留上下留白，设计行高是下限，较大的字体可以继续撑开整行。</summary>
    internal static int RowHeight(Control owner, int designHeight, int verticalSpace = 10)
    {
        if (RowDensity(owner) == SettingsDensity.Comfortable) designHeight = Math.Max(48, designHeight);
        int textHeight = TextRenderer.MeasureText("国", owner.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height;
        return Math.Max(owner.LogicalToDeviceUnits(designHeight), textHeight + owner.LogicalToDeviceUnits(verticalSpace));
    }

    /// <summary>按四边各自的原始逻辑像素计算边距，连续跨屏时不会累积舍入误差。</summary>
    internal static Padding Space(Control owner, int left, int top, int right, int bottom) =>
        new(owner.LogicalToDeviceUnits(left), owner.LogicalToDeviceUnits(top),
            owner.LogicalToDeviceUnits(right), owner.LogicalToDeviceUnits(bottom));

    /// <summary>把分组、标题和说明的外间距绑定到各自的显示器。</summary>
    internal static void Margin(Control owner, int left, int top, int right, int bottom) =>
        Bind(owner, () => owner.Margin = Space(owner, left, top, right, bottom));
}
