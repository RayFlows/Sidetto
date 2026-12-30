/*
 * 文件职责：首页装扮和设置按钮样式共用预览格。每一组单独处理方向键、选中状态和读屏名称。
 */
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal abstract class AppearanceOption : RadioButton
{
    protected const TextFormatFlags Centered = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

    /// <summary>让同组的单选按钮共用一个父控件，按选项数量均分宽度。</summary>
    internal static SettingsList Group(string title, params AppearanceOption[] options)
    {
        SettingsList group = new() { AccessibleName = title, AccessibleRole = AccessibleRole.Grouping,
            ColumnCount = options.Length, RowCount = 1 };
        group.ColumnStyles.Clear();
        DrawerMetrics.Bind(group, () => group.Padding = DrawerMetrics.Space(group, 3, 3, 3, 3));
        for (int i = 0; i < options.Length; i++)
        {
            group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / options.Length));
            group.Controls.Add(options[i], i, 0);
        }
        return group;
    }

    /// <summary>恢复选中项后再绑定操作，打开页面时不写入偏好。</summary>
    protected AppearanceOption(Font text, bool selected)
    {
        Font = text;
        Cursor = Cursors.Hand;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Checked = selected;
        MouseEnter += (_, _) => Invalidate();
        MouseLeave += (_, _) => Invalidate();
        DrawerMetrics.Bind(this, () => MinimumSize = new Size(0, DrawerMetrics.RowHeight(this, 70, 52)));
    }

    /// <summary>在文字上方的预留区域居中绘制样式图案。</summary>
    protected abstract void PaintSample(Graphics graphics, Rectangle area);

    /// <summary>按同一个轴心居中图案和名称。勾选标记只占右上角，切换时文字位置保持不变。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(PaperFieldSurface.Paper);
        bool hover = ClientRectangle.Contains(PointToClient(MousePosition));
        if (Checked || hover)
        {
            using SolidBrush fill = new(Checked ? Color.FromArgb(239, 219, 183) : PaperFieldSurface.Hover);
            using var path = BronzeWindowFrame.Outline(ClientRectangle, LogicalToDeviceUnits(6));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.FillPath(fill, path);
        }
        Rectangle sample = new(0, LogicalToDeviceUnits(6), Width, LogicalToDeviceUnits(34));
        PaintSample(g, sample);
        if (Checked)
        {
            int left = Width - LogicalToDeviceUnits(18);
            using Pen tick = new(PaperFieldSurface.Brass, Math.Max(1, DeviceDpi / 80f));
            g.DrawLines(tick, new Point[] { new(left, LogicalToDeviceUnits(12)),
                new(left + LogicalToDeviceUnits(3), LogicalToDeviceUnits(15)),
                new(left + LogicalToDeviceUnits(9), LogicalToDeviceUnits(9)) });
        }
        TextRenderer.DrawText(g, Text, Font, Rectangle.FromLTRB(0, sample.Bottom, Width, Height - LogicalToDeviceUnits(3)),
            PaperFieldSurface.Ink, Centered);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}

internal sealed class SettingsStyleOption : AppearanceOption
{
    private readonly SettingsArtwork _artwork;
    private readonly Font _symbols;
    internal SettingsEntryStyle Style { get; }

    /// <summary>将设置入口的名称与实际图标配对。</summary>
    internal SettingsStyleOption(SettingsEntryStyle style, SettingsArtwork artwork, Font text, Font symbols,
        bool selected, Action<SettingsEntryStyle> choose) : base(text, selected)
    {
        _artwork = artwork;
        _symbols = symbols;
        Style = style;
        Text = style switch
        {
            SettingsEntryStyle.Brass => UiText.BrassGear,
            SettingsEntryStyle.Paperclip => UiText.PaperClip,
            _ => UiText.StandardIcon,
        };
        CheckedChanged += (_, _) => { if (Checked) choose(Style); };
    }

    /// <summary>以静止状态展示标题栏的设置按钮。</summary>
    protected override void PaintSample(Graphics graphics, Rectangle area)
    {
        Rectangle icon = new((area.Width - area.Height) / 2, area.Top, area.Height, area.Height);
        if (Style == SettingsEntryStyle.Standard)
            TextRenderer.DrawText(graphics, "\uE713", _symbols, icon, PaperFieldSurface.Ink, Centered);
        else _artwork.Paint(graphics, icon, Style, 0);
    }
}
