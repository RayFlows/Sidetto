/*
 * 文件名称：PaperCommandButton.cs
 * 文件职责：为首页、设置侧栏、凭据窗口和标题栏提供同一圆角轮廓及交互反馈。
 * 输入边界：由 WinForms Button 处理回车、空格、助记键和辅助技术调用，此处只绘制外观。
 * 绘制约定：按钮面和底色单独绘制，使抗锯齿圆角可以透出首页纸纹或标题栏颜色。
 */
using System.Drawing.Drawing2D;

namespace Sidetto.App;

internal class PaperCommandButton : Button
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Color FaceColor { get; set; } = PaperFieldSurface.Paper;
    /// <summary>圆形导航键使用短边作为直径，交互反馈始终填充同一圆面。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Circular { get; init; }
    private bool? _expanded;

    /// <summary>在右侧留出展开指示器的位置。普通命令按钮不绘制指示器。</summary>
    internal void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;
        Invalidate();
    }

    private bool _hovered;
    private bool _spaceDown;
    private bool _default;

    /// <summary>启用双缓冲和透明底，跟踪指针及空格键状态，让鼠标和键盘操作得到对应的反馈。</summary>
    internal PaperCommandButton()
    {
        FlatStyle = FlatStyle.Flat;
        BackColor = Color.Transparent;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        MouseEnter += (_, _) => SetHovered(true);
        MouseLeave += (_, _) => SetHovered(false);
        MouseCaptureChanged += (_, _) => Invalidate();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Space) { _spaceDown = true; Invalidate(); } };
        KeyUp += (_, e) => { if (e.KeyCode == Keys.Space) { _spaceDown = false; Invalidate(); } };
        LostFocus += (_, _) => { _spaceDown = false; Invalidate(); };
    }

    /// <summary>鼠标在按钮内连续移动时只在进出边界那一刻重绘。</summary>
    internal void SetHovered(bool value)
    {
        if (_hovered == value) return;
        _hovered = value;
        Invalidate();
    }

    /// <summary>创建弹窗底部的命令按钮。宽度随文字增长，主操作使用黄铜底色。</summary>
    internal static PaperCommandButton DialogAction(string text, bool accent = false) => new()
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new(9, 4, 9, 4),
        Margin = new(4, 3, 0, 3), FaceColor = accent ? PaperFieldSurface.Brass : PaperFieldSurface.Hover,
        ForeColor = accent ? Color.White : PaperFieldSurface.Ink
    };

    /// <summary>保留窗体的默认按钮语义，让默认操作获得轻微强调的底色。</summary>
    public override void NotifyDefault(bool value)
    {
        base.NotifyDefault(value);
        _default = value;
        Invalidate();
    }

    /// <summary>自绘按钮可能跳过背景擦除。透明按钮从父容器按实际位置取得纸纹或壁纸。</summary>
    protected void PaintBacking(PaintEventArgs e)
    {
        if (BackColor.A < 255 && Parent != null) base.OnPaintBackground(e);
        else e.Graphics.Clear(BackColor);
    }

    /// <summary>绘制固定位置的圆角按钮与标签，用纯色填充区分普通、悬停、按下和禁用状态。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        PaintBacking(e);
        Color fill = FaceColor;
        Color text = Enabled ? ForeColor : SystemColors.GrayText;
        bool pressed = Enabled && (_spaceDown || (_hovered && Capture && (MouseButtons & MouseButtons.Left) != 0));
        if (!Enabled) fill = ControlPaint.Light(FaceColor, .3f);
        else if (pressed) fill = Mix(FaceColor, PaperFieldSurface.Brass, .32f);
        else if (Focused && ShowFocusCues) fill = Mix(FaceColor, ContrastingTint(), .26f);
        else if (_hovered)
            fill = FlatAppearance.MouseOverBackColor.IsEmpty ? Mix(FaceColor, ContrastingTint(), .18f) : FlatAppearance.MouseOverBackColor;
        else if (_default) fill = Mix(FaceColor, ContrastingTint(), .08f);

        float scale = DeviceDpi / 96f;
        var face = new RectangleF(0, 0, Width, Height);
        if (face.Width < 2 || face.Height < 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using SolidBrush surface = new(fill);
        if (Circular)
        {
            float diameter = Math.Min(face.Width, face.Height);
            e.Graphics.FillEllipse(surface, (face.Width - diameter) / 2, (face.Height - diameter) / 2, diameter, diameter);
        }
        else
        {
            using GraphicsPath outline = RoundedOutline(face, 8 * scale);
            e.Graphics.FillPath(surface, outline);
        }
        Rectangle content = ClientRectangle;
        content = Rectangle.FromLTRB(content.Left + Padding.Left, content.Top, content.Right - Padding.Right, content.Bottom);
        TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        flags |= TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
        if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
        if (_expanded is bool open)
            PaintChevron(e.Graphics, this, Width - LogicalToDeviceUnits(18), open, Enabled ? PaperFieldSurface.Brass : SystemColors.GrayText);
        TextRenderer.DrawText(e.Graphics, Text, Font, content, text, flags);
    }

    /// <summary>按按钮明度选择交互色，深色主命令和浅色导航都能清晰地显示整面反馈。</summary>
    private Color ContrastingTint() => FaceColor.GetBrightness() < .5f ? Color.White : PaperFieldSurface.Brass;

    /// <summary>用相同的圆头折线提示展开方向，避免不同字体的箭头字形偏小或偏离基线。</summary>
    internal static void PaintChevron(Graphics graphics, Control owner, float x, bool open, Color ink)
    {
        float unit = owner.DeviceDpi / 96f;
        float y = owner.Height / 2f;
        float dy = (open ? -2.5f : 2.5f) * unit;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using Pen pen = new(ink, 1.8f * unit) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawLines(pen, new PointF[] { new(x - 5 * unit, y - dy), new(x, y + dy), new(x + 5 * unit, y - dy) });
    }

    /// <summary>用四段四分之一圆确定实际圆角半径，窄按钮的半径限制为短边的一半。</summary>
    internal static GraphicsPath RoundedOutline(RectangleF bounds, float radius)
    {
        // 以半像素为路径边界，避免 GDI+ 在整数边界上把抗锯齿像素混成一圈深色毛边。
        if (bounds.Width > 1 && bounds.Height > 1)
            bounds = RectangleF.FromLTRB(bounds.Left + .5f, bounds.Top + .5f,
                bounds.Right - .5f, bounds.Bottom - .5f);
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        GraphicsPath path = new();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>将按钮底色略微染成暖金色，提供按压反馈。</summary>
    private static Color Mix(Color source, Color tint, float amount) => Color.FromArgb(
        (int)Math.Round(source.R + (tint.R - source.R) * amount),
        (int)Math.Round(source.G + (tint.G - source.G) * amount),
        (int)Math.Round(source.B + (tint.B - source.B) * amount));
}
