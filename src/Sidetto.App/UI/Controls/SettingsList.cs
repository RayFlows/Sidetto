/*
 * 文件名称：SettingsList.cs
 * 文件职责：将设置按功能排进同一圆角分组，提供整行操作、行内选项和二态开关。
 * 交互约定：沿用原生按钮和复选框的键盘及辅助功能语义，分隔线仅绘制在可见行之间。
 */
using System.Drawing.Drawing2D;

namespace Sidetto.App;

/// <summary>为整个页面指定布局密度，滚动条、窗口宽度和显示缩放不影响密度选择。</summary>
internal sealed class SettingsPageHost(SettingsDensity density) : Panel
{
    internal SettingsDensity Density { get; } = density;
}

internal sealed class SettingsList : TableLayoutPanel, ISettingsRowHost
{
    /// <summary>同一组控件可在首页和预览窗口之间移动，按当前宿主决定行高。</summary>
    SettingsDensity ISettingsRowHost.Density
    {
        get
        {
            for (Control? parent = Parent; parent != null; parent = parent.Parent)
                if (parent is SettingsPageHost host) return host.Density;
            return SettingsDensity.Compact;
        }
    }

    /// <summary>创建按内容增高的单列分组，由外层滚动区域决定行宽。</summary>
    internal SettingsList(int topGap = 2, int bottomGap = 4)
    {
        DoubleBuffered = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        DrawerMetrics.Margin(this, 0, topGap, 0, bottomGap);
        Padding = Padding.Empty;
        BackColor = PaperFieldSurface.Paper;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    /// <summary>添加独占一行的控件，隐藏行不再占用垂直空间。</summary>
    internal void AddRow(Control row)
    {
        int index = RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.Margin = Padding.Empty;
        row.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(row, 0, index);
        WatchRowBoundary(row);
    }

    /// <summary>相邻行共享一条分隔线。指针穿过原生输入框或行边界时，让两侧都重新判断分隔线。</summary>
    private void WatchRowBoundary(Control part)
    {
        part.MouseEnter += RefreshBoundaries;
        part.MouseLeave += RefreshBoundaries;
        part.GotFocus += RefreshBoundaries;
        part.LostFocus += RefreshBoundaries;
        foreach (Control child in part.Controls) WatchRowBoundary(child);
    }

    /// <summary>只重画当前行及下一行顶部的分隔线，避免鼠标经过时刷新整组原生编辑器。</summary>
    private void RefreshBoundaries(object? sender, EventArgs e)
    {
        if (sender is not Control row || !IsHandleCreated || Disposing) return;
        while (row.Parent is { } parent && parent != this) row = parent;
        if (row.Parent != this) return;
        row.Invalidate();
        // 隐藏的条件行可能仍占用原来的窗口坐标，分隔线属于下一条可见行。
        var next = GetChildAtPoint(new Point(row.Left + row.Width / 2, row.Bottom), GetChildAtPointSkip.Invisible);
        next?.Invalidate(new Rectangle(0, 0, next.Width, LogicalToDeviceUnits(1)));
    }

    /// <summary>把内部分隔线画在下一行的首个像素内。两侧任一行悬停时都让出整条线。</summary>
    internal void PaintDividerAbove(Graphics graphics, Control row, Color fill)
    {
        if (row.Top <= 0 || fill != PaperFieldSurface.Paper) return;
        Point above = new(row.Left + row.Width / 2, row.Top - 1);
        Control? previous = GetChildAtPoint(above, GetChildAtPointSkip.Invisible);
        if (previous == null || (previous.Enabled && previous.Bounds.Contains(PointToClient(MousePosition)))) return;
        int inset = LogicalToDeviceUnits(PaperFieldSurface.TextInset);
        using SolidBrush rule = new(Color.FromArgb(226, 216, 197));
        graphics.FillRectangle(rule, inset, 0, Math.Max(0, row.Width - 2 * inset), LogicalToDeviceUnits(1));
    }

    /// <summary>隐藏或显示条件字段后重画相邻行，使新的首尾行立即得到正确的圆角。</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!IsHandleCreated || Disposing) return;
        Invalidate();
        foreach (Control row in Controls)
            if (row.Visible) row.Invalidate();
    }

    /// <summary>在整组外沿绘出纸色圆角，内部分隔线随各行的交互状态绘制。</summary>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        PaperFieldSurface.Paint(e.Graphics, this, BackColor);
    }
}

internal sealed class SettingsActionRow : Button
{
    private readonly bool _disclosure;
    private bool? _selected;
    private string? _value;
    private Color _valueColor;

    /// <summary>建立可整行点击的操作，导航行在右边显示进入符号。</summary>
    internal SettingsActionRow(string caption, Font font, EventHandler click, bool disclosure = false, bool? selected = null)
    {
        Text = caption;
        Font = font;
        _disclosure = disclosure;
        _selected = selected;
        if (selected.HasValue) AccessibleRole = AccessibleRole.RadioButton;
        if (selected == true) AccessibleDescription = UiText.SelectedAccount;
        DrawerMetrics.BindRow(this, () => Height = DrawerMetrics.RowHeight(this, 36));
        BackColor = PaperFieldSurface.Paper;
        ForeColor = PaperFieldSurface.Ink;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Click += click;
    }

    internal bool? Selected => _selected;

    /// <summary>在同一组选项之间切换选中状态，沿用账户选择的单选圆点与辅助说明。</summary>
    internal void SetSelected(bool? selected)
    {
        if (_selected == selected) return;
        _selected = selected;
        AccessibleRole = selected.HasValue ? AccessibleRole.RadioButton : AccessibleRole.PushButton;
        AccessibleDescription = selected == true ? UiText.SelectedAccount : "";
        Invalidate();
    }

    /// <summary>单独更新行尾可编辑值，并将当前值和操作方式一起提供给屏幕阅读器。</summary>
    internal void SetEditableValue(string value, Color color, string hint)
    {
        _value = value;
        _valueColor = color;
        AccessibleDescription = string.Format(UiText.Detail, value, hint);
        Invalidate();
    }

    /// <summary>将操作名靠左排版，为指针停留、键盘焦点与禁用状态提供反馈。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = PaperFieldSurface.RowColor(this, Focused && ShowFocusCues, Capture && MouseButtons == MouseButtons.Left);
        PaperFieldSurface.Paint(e.Graphics, this, fill);
        Rectangle text = PaperFieldSurface.Content(this);
        var arrow = text;
        if (_selected.HasValue || _disclosure && Enabled) text.Width = Math.Max(0, text.Width - LogicalToDeviceUnits(22));
        if (_value != null)
        {
            int labelWidth = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int gap = LogicalToDeviceUnits(8);
            int split = Math.Min(text.Right, text.Left + labelWidth + gap);
            var valueBox = Rectangle.FromLTRB(split, text.Top, text.Right, text.Bottom);
            string display = _value;
            // 较长的组合优先收紧加号两侧的空白，保留每个键名和固定的右侧内边距。
            if (TextRenderer.MeasureText(e.Graphics, display, Font, Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > valueBox.Width)
                display = display.Replace(" + ", "+");
            TextRenderer.DrawText(e.Graphics, display, Font, valueBox,
                Enabled ? _valueColor : SystemColors.GrayText, PaperFieldSurface.RowText | TextFormatFlags.Right);
            text.Width = Math.Max(0, valueBox.Left - gap - text.Left);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, text, Enabled ? ForeColor : SystemColors.GrayText,
            PaperFieldSurface.RowText);
        if (_selected is bool selected)
            PaperFieldSurface.PaintRadio(e.Graphics, this, arrow.Right - LogicalToDeviceUnits(8), selected);
        else if (_disclosure && Enabled) TextRenderer.DrawText(e.Graphics, "›", Font, arrow, PaperFieldSurface.Brass,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

internal sealed class SettingsSwitch : CheckBox
{
    private readonly PaperInfoButton? _info;

    /// <summary>建立可整行切换的复选框。可选的说明按钮紧随设置名称，单独接收点击。</summary>
    internal SettingsSwitch(string caption, Font font, PaperInfoButton? info = null)
    {
        Text = caption;
        Font = font;
        AutoSize = false;
        BackColor = PaperFieldSurface.Paper;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        _info = info;
        if (info != null)
        {
            info.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            info.BackColor = BackColor;
            Controls.Add(info);
            info.SizeChanged += (_, _) => ArrangeCaption();
        }
        DrawerMetrics.BindRow(this, ArrangeCaption);
        SizeChanged += (_, _) => ArrangeCaption();
        TextChanged += (_, _) => ArrangeCaption();
    }

    private const TextFormatFlags CaptionFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter;

    /// <summary>保留滑块和说明按钮的位置。较长的名称在两者左侧换行，按实际行数撑开分组。</summary>
    private void ArrangeCaption()
    {
        int minimum = DrawerMetrics.RowHeight(this, 36);
        Rectangle text = PaperFieldSurface.Content(this);
        int available = text.Width - LogicalToDeviceUnits(44) - (_info?.Width ?? 0);
        if (!IsHandleCreated || available < LogicalToDeviceUnits(50))
        {
            Height = minimum;
            return;
        }
        using var graphics = CreateGraphics();
        var size = TextRenderer.MeasureText(graphics, Text, Font, new Size(available, 0), CaptionFlags);
        Height = Math.Max(minimum, size.Height + LogicalToDeviceUnits(10));
        if (_info == null) return;
        // 信息字形的圆心比按钮中心略高，补偿字形留白，使圆心与同一行的开关对齐。
        int top = (Height - _info.Height) / 2 + LogicalToDeviceUnits(2);
        _info.Location = new Point(text.Left + Math.Min(available, size.Width + LogicalToDeviceUnits(2)), top);
    }

    /// <summary>用滑块位置和轨道颜色共同表示状态，键盘焦点仍然可见。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = PaperFieldSurface.RowColor(this, Focused && ShowFocusCues, Capture && MouseButtons == MouseButtons.Left);
        // 说明按钮有独立的窗口。侧栏换边后整行可能单独重绘，同色时也需要补画图标。
        if (_info != null)
        {
            if (_info.BackColor != fill) _info.BackColor = fill;
            else _info.Invalidate();
        }
        PaperFieldSurface.Paint(e.Graphics, this, fill);
        Rectangle text = PaperFieldSurface.Content(this);
        int right = text.Right;
        text.Width = Math.Max(0, (_info?.Left ?? right - LogicalToDeviceUnits(44)) - text.Left);
        TextRenderer.DrawText(e.Graphics, Text, Font, text, Enabled ? PaperFieldSurface.Ink : SystemColors.GrayText, CaptionFlags);
        DrawTrack(e.Graphics, this, right, Checked);
    }

    /// <summary>让普通偏好与应用行共用相同的滑块尺寸、配色与对齐方式。</summary>
    internal static void DrawTrack(Graphics graphics, Control row, int right, bool active)
    {
        int w = row.LogicalToDeviceUnits(36), h = row.LogicalToDeviceUnits(20), inset = row.LogicalToDeviceUnits(2);
        Rectangle track = new(right - w, (row.Height - h) / 2, w, h);
        using GraphicsPath path = new();
        path.AddArc(track.X, track.Y, h, h, 90, 180);
        path.AddArc(track.Right - h, track.Y, h, h, 270, 180);
        path.CloseFigure();
        using SolidBrush brush = new(!row.Enabled ? Color.FromArgb(207, 202, 192) :
            active ? Color.FromArgb(71, 113, 95) : Color.FromArgb(158, 150, 134));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.FillPath(brush, path);
        graphics.FillEllipse(Brushes.White, (active ? track.Right - h : track.Left) + inset,
            track.Top + inset, h - 2 * inset, h - 2 * inset);
    }
}

/// <summary>原生编辑器与字段名共用整行底色，只有可编辑区域接受文字输入。</summary>
internal sealed class SettingsInputRow : Panel
{
    private readonly Control _input;
    private readonly Button? _trailingAction;
    private readonly bool _stacked;
    private bool _invalid;
    private static readonly Color FieldPaper = Color.FromArgb(255, 253, 247);

    /// <summary>将名称错误标记留在当前输入框，不改变其高度或焦点。</summary>
    internal void SetInvalid(bool invalid)
    {
        if (_invalid == invalid) return;
        _invalid = invalid;
        Invalidate();
    }

    private Rectangle FieldBounds
    {
        get
        {
            var bounds = PaperFieldSurface.Content(this);
            int top = Font.Height + LogicalToDeviceUnits(15);
            return Rectangle.FromLTRB(bounds.Left, top, bounds.Right, Height - LogicalToDeviceUnits(8));
        }
    }

    /// <summary>绑定编辑器的鼠标和焦点状态。文本值、选区、密码遮罩均由原生输入控件管理。</summary>
    internal SettingsInputRow(string caption, Control input, Font font, Button? trailingAction = null, bool stacked = false)
    {
        _stacked = stacked;
        _input = input;
        _trailingAction = trailingAction;
        Font = font;
        Text = input.AccessibleName = caption;
        DoubleBuffered = true;
        ResizeRedraw = true;
        input.BackColor = stacked ? FieldPaper : PaperFieldSurface.Paper;
        if (stacked && trailingAction is PaperCommandButton reset) reset.BackColor = reset.FaceColor = FieldPaper;
        input.ForeColor = PaperFieldSurface.EditableInk;
        input.Font = font;
        Controls.Add(input);
        if (trailingAction != null)
        {
            Controls.Add(trailingAction);
            trailingAction.MouseEnter += RefreshField;
            trailingAction.MouseLeave += RefreshField;
            trailingAction.GotFocus += RefreshField;
            trailingAction.LostFocus += RefreshField;
        }
        DrawerMetrics.BindRow(this, () => Height = stacked
            ? Font.Height + LogicalToDeviceUnits(23) + Math.Max(LogicalToDeviceUnits(34), input.PreferredSize.Height + LogicalToDeviceUnits(10))
            : Math.Max(DrawerMetrics.RowHeight(this, 39), input.PreferredSize.Height + LogicalToDeviceUnits(8)));
        MouseEnter += RefreshField;
        MouseLeave += RefreshField;
        input.MouseEnter += RefreshField;
        input.MouseLeave += RefreshField;
        input.GotFocus += RefreshField;
        input.LostFocus += RefreshField;
    }

    /// <summary>在同一列放置各编辑器，右边留出与开关一致的空隙，上下居中显示文字。</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_input is null) return;
        Rectangle content = _stacked ? FieldBounds : PaperFieldSurface.Content(this);
        int left = content.Left + (_stacked ? LogicalToDeviceUnits(9) : Math.Max(LogicalToDeviceUnits(76),
            TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding).Width + LogicalToDeviceUnits(8)));
        int right = content.Right - (_stacked ? LogicalToDeviceUnits(4) : 0);
        if (_trailingAction != null)
        {
            int size = Math.Clamp(content.Height - LogicalToDeviceUnits(4), 1, LogicalToDeviceUnits(30));
            _trailingAction.SetBounds(right - size, content.Top + (content.Height - size) / 2, size, size);
            right = _trailingAction.Left - LogicalToDeviceUnits(4);
        }
        _input.SetBounds(left, content.Top + (content.Height - _input.Height) / 2, Math.Max(1, right - left), _input.Height);
    }

    /// <summary>在行与子窗口交界处重新计算整行命中，防止鼠标经过输入框时出现异色矩形。</summary>
    private void RefreshField(object? sender, EventArgs e)
    {
        if (!_stacked) _input.BackColor = PaperFieldSurface.RowColor(this, ContainsFocus);
        Invalidate();
    }

    /// <summary>点击框内留白也能进入原生编辑器。</summary>
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_stacked && e.Button == MouseButtons.Left && FieldBounds.Contains(e.Location)) _input.Focus();
    }

    /// <summary>账户字段采用标题下的完整输入框，其余设置保留同行样式。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        PaperFieldSurface.Paint(e.Graphics, this, _stacked ? PaperFieldSurface.Paper : _input.BackColor);
        var caption = PaperFieldSurface.Content(this);
        if (_stacked)
        {
            var bounds = FieldBounds;
            caption.Height = bounds.Top;
            if (bounds.Width > 1 && bounds.Height > 1)
            {
                float scale = DeviceDpi / 96f;
                Color edge = _invalid ? Color.FromArgb(150, 65, 52) : ContainsFocus ? PaperFieldSurface.EditableInk : Color.FromArgb(201, 181, 150);
                using var path = PaperCommandButton.RoundedOutline(bounds, 5 * scale);
                using var fill = new SolidBrush(FieldPaper);
                using var outline = new Pen(edge, scale);
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(outline, path);
            }
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, caption,
            Enabled ? PaperFieldSurface.Ink : SystemColors.GrayText, PaperFieldSurface.RowText);
    }
}
