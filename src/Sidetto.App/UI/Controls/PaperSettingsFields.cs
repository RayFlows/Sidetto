/*
 * 文件名称：PaperSettingsFields.cs
 * 文件职责：为侧栏提供统一的文字边距、无描边的纸色分组，以及占满整行的原生下拉选项。
 * 输入边界：选择、键盘导航与辅助功能沿用 ComboBox。日志文字由 RichTextBox 负责。
 * 缩放约定：圆角、箭头和文字留白使用逻辑像素，随所在显示器的 DPI 缩放。
 */
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Sidetto.App;

internal static partial class PaperFieldSurface
{
    internal const int TextInset = 14;
    internal const TextFormatFlags RowText = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

    /// <summary>计算整行的文字内沿。标题、字段和动作使用同一条逻辑像素基线。</summary>
    internal static Rectangle Content(Control row) =>
        Rectangle.Inflate(row.ClientRectangle, -row.LogicalToDeviceUnits(TextInset), 0);

    /// <summary>账户和类型使用同一种单选标记，箭头只用于进入下一页。</summary>
    internal static void PaintRadio(Graphics graphics, Control owner, float x, bool selected)
    {
        float unit = owner.DeviceDpi / 96f, y = owner.Height / 2f;
        Color ink = !owner.Enabled ? SystemColors.GrayText : selected ? EditableInk : Brass;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(ink, 1.5f * unit);
        graphics.DrawEllipse(pen, x - 7 * unit, y - 7 * unit, 14 * unit, 14 * unit);
        if (!selected) return;
        using var dot = new SolidBrush(ink);
        graphics.FillEllipse(dot, x - 4 * unit, y - 4 * unit, 8 * unit, 8 * unit);
    }

    /// <summary>按整行命中判断交互底色。键盘焦点使用较深的填色，禁用行保留普通纸色。</summary>
    internal static Color RowColor(Control row, bool focus, bool pressed = false)
    {
        if (!row.Enabled) return Paper;
        if (pressed) return Pressed;
        if (focus) return Focus;
        return row.ClientRectangle.Contains(row.PointToClient(Control.MousePosition)) ? Hover : Paper;
    }

    /// <summary>在控件的客户区内绘制纸面。分组内的行共用父组的圆角坐标，悬停时只裁去最外侧的四角。</summary>
    internal static void Paint(Graphics graphics, Control field, Color fill)
    {
        Control group = field.Parent is SettingsList list ? list : field;
        Rectangle bounds = group.ClientRectangle;
        if (group != field) bounds.Offset(-field.Left, -field.Top);
        Control? canvas = group.Parent;
        while (canvas?.BackColor.A == 0) canvas = canvas.Parent;
        graphics.Clear(canvas?.BackColor ?? field.BackColor);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        float radius = Math.Min(8 * field.DeviceDpi / 96f, Math.Min(bounds.Width, bounds.Height) / 2f);
        using GraphicsPath outline = PaperCommandButton.RoundedOutline(bounds, radius);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using SolidBrush background = new(fill);
        graphics.FillPath(background, outline);
        if (group != field && group is SettingsList rows) rows.PaintDividerAbove(graphics, field, fill);
    }
}

/// <summary>侧栏标题和说明。使用与行内标签相同的文字绘制规则，避免系统 Label 额外补入字距。</summary>
internal sealed class SettingsCaption : Label
{
    /// <summary>生成设置分组下的小字说明，在同一条文字基线上按侧栏宽度自动换行。</summary>
    internal static SettingsCaption Footnote(string text, Font smallFont)
    {
        SettingsCaption caption = new() { Text = text, Font = smallFont, ForeColor = Color.FromArgb(101, 85, 67),
            AutoSize = true, Dock = DockStyle.Top };
        DrawerMetrics.Margin(caption, PaperFieldSurface.TextInset, 2, PaperFieldSurface.TextInset, 0);
        return caption;
    }

    /// <summary>沿指定的文字边缘绘制，外部布局统一承担缩进。保留 Label 的测量、换行与辅助功能。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var align = TextAlign == ContentAlignment.MiddleRight ? TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | align);
    }
}

/// <summary>设置分组只显示标题文字，标题下的短线由页头或日志标题统一绘制。</summary>
internal sealed class SectionHeadingCaption : Label
{
    /// <summary>根据字体和显示器缩放为组标题预留高度。</summary>
    internal SectionHeadingCaption(string text, Font font)
    {
        Text = text;
        Font = font;
        AutoSize = false;
        Dock = DockStyle.Top;
        Margin = Padding.Empty;
        BackColor = Color.Transparent;
        ForeColor = PaperFieldSurface.Ink;
        DoubleBuffered = true;
        DrawerMetrics.Bind(this, () =>
        {
            int height = Math.Max(Font.Height + LogicalToDeviceUnits(5), LogicalToDeviceUnits(25));
            if (Height != height) Height = height;
        });
    }

    /// <summary>分组标题沿设置行的文字边缘绘制，避免 GDI Label 的额外字距。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle(LogicalToDeviceUnits(PaperFieldSurface.TextInset), 0,
                Math.Max(1, Width - LogicalToDeviceUnits(PaperFieldSurface.TextInset * 2)),
                Math.Max(1, Height - LogicalToDeviceUnits(3))),
            ForeColor, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>纸色下拉框。收拢时绘制字段与箭头，展开时在系统选项列表上绘制同色纸底和选中条。</summary>
internal sealed class PaperComboBox : SettingsComboBox
{
    /// <summary>建立只读选择器，保留系统下拉列表和可访问名称。</summary>
    internal PaperComboBox(string label)
    {
        AccessibleName = label;
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = PaperFieldSurface.Paper;
        ForeColor = PaperFieldSurface.Ink;
        Cursor = Cursors.Hand;
        MouseEnter += (_, _) => Invalidate();
        MouseLeave += (_, _) => Invalidate();
        GotFocus += (_, _) => Invalidate();
        LostFocus += (_, _) => Invalidate();
        ConfirmedItemChanged += (_, _) => Invalidate();
        DropDownClosed += (_, _) => Invalidate();
        // 原生只读组合框在选项高度之外另加六个设备像素作为收拢框边缘。
        AutoSize = true;
        DrawerMetrics.BindRow(this, () =>
        {
            int height = DrawerMetrics.RowHeight(this, 36);
            ItemHeight = height - 6;
            Parent?.PerformLayout(this, nameof(PreferredSize));
        });
    }

    /// <summary>让表格按当前的收拢高度留位，避免跨页后仍为下拉框分配旧行高。</summary>
    public override Size GetPreferredSize(Size proposedSize) =>
        new(base.GetPreferredSize(proposedSize).Width, ItemHeight + 6);

    /// <summary>整个选择行都是同一个原生控件。左边绘制字段名，右边绘制当前值和展开标记。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        bool open = DroppedDown;
        Color ink = Enabled ? ForeColor : SystemColors.GrayText;
        PaperFieldSurface.Paint(e.Graphics, this, PaperFieldSurface.RowColor(this, Focused && ShowFocusCues, open));
        Rectangle content = PaperFieldSurface.Content(this);
        // 名称短时把空余宽度让给组合值，避免实际尺寸、暂停时长等选项只显示一半。
        Rectangle label = content;
        int gap = LogicalToDeviceUnits(8);
        int nameWidth = TextRenderer.MeasureText(e.Graphics, AccessibleName, Font, Size.Empty,
            PaperFieldSurface.RowText & ~TextFormatFlags.EndEllipsis).Width;
        label.Width = Math.Min(Math.Max(0, content.Width - 3 * gap), nameWidth);
        TextRenderer.DrawText(e.Graphics, AccessibleName, Font, label, ink, PaperFieldSurface.RowText);
        Rectangle value = Rectangle.FromLTRB(label.Right + gap, 0, content.Right - 2 * gap, Height);
        TextRenderer.DrawText(e.Graphics, GetItemText(ConfirmedItem), Font, value, Enabled ? PaperFieldSurface.EditableInk : ink,
            PaperFieldSurface.RowText | TextFormatFlags.Right);

        PaperCommandButton.PaintChevron(e.Graphics, this, content.Right - LogicalToDeviceUnits(5), open,
            Enabled ? PaperFieldSurface.EditableInk : ink);
    }

    /// <summary>为系统弹出的列表项加上暖金选中底色，使用与关闭状态一致的字距和文字起点。</summary>
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using SolidBrush fill = new(selected ? Color.FromArgb(231, 214, 184) : BackColor);
        e.Graphics.FillRectangle(fill, e.Bounds);
        Rectangle text = e.Bounds;
        text.Inflate(-LogicalToDeviceUnits(9), 0);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, text, ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        base.OnDrawItem(e);
    }

    /// <summary>展开时同步箭头方向，在支持此设置的桌面上为原生浮层应用小圆角。</summary>
    protected override void OnDropDown(EventArgs e)
    {
        base.OnDropDown(e);
        Invalidate();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        ComboInfo info = new() { Size = Marshal.SizeOf<ComboInfo>() };
        if (GetComboBoxInfo(Handle, ref info) && info.List != 0)
        {
            const int cornerPreference = 33, roundSmall = 3;
            DwmSetWindowAttribute(info.List, cornerPreference, roundSmall, sizeof(int));
        }
    }

    /// <summary>对应 Windows 的 COMBOBOXINFO，列出字段、按钮和独立列表窗口。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        internal int Size;
        internal Rectangle ItemBounds, ButtonBounds;
        internal uint ButtonState;
        internal nint Combo, Edit, List;
    }

    /// <summary>取得当前控件自己的弹出列表句柄。</summary>
    [DllImport("user32.dll")]
    private static extern bool GetComboBoxInfo(nint combo, ref ComboInfo info);

    /// <summary>把浮层圆角交给桌面合成器处理，列表仍由系统负责命中和滚动。</summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
