// 文件职责：在首页和侧栏绘制同一套账户选项，说明按钮独立响应点击。
namespace Sidetto.App;

internal sealed class AccountChoice : Button
{
    private readonly Font _small, _symbols;
    private readonly string _symbol;
    private readonly PaperInfoButton? _info;
    private string _detail = "";
    private bool? _selected;
    private bool _readOnly;
    private const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    /// <summary>使用主窗口已有的字体，按可用宽度折行副标题。</summary>
    internal AccountChoice(Font title, Font small, Font symbols, string symbol, EventHandler action, PaperInfoButton? info = null)
    {
        Font = title;
        _small = small;
        _symbols = symbols;
        _symbol = symbol;
        _info = info;
        if (info != null) Controls.Add(info);
        Click += action;
        Anchor = AnchorStyles.Left | AnchorStyles.Right;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        DoubleBuffered = ResizeRedraw = true;
        SizeChanged += (_, _) => Measure();
        DrawerMetrics.Bind(this, Measure);
        DrawerMetrics.Margin(this, 0, 4, 0, 4);
    }

    /// <summary>已有子会话只说明所属账户，不提供点击、键盘焦点或导航提示。</summary>
    internal void Present(string title, string detail, bool? selected, bool showInfo = false, bool readOnly = false)
    {
        if (Text == title && _detail == detail && _selected == selected && _readOnly == readOnly) return;
        if (_readOnly != readOnly)
        {
            _readOnly = readOnly;
            Enabled = TabStop = !readOnly;
            Cursor = readOnly ? Cursors.Default : Cursors.Hand;
        }
        Text = title;
        AccessibleRole = readOnly ? AccessibleRole.StaticText :
            selected.HasValue ? AccessibleRole.RadioButton : AccessibleRole.PushButton;
        AccessibleName = selected == true ? title + " · " + UiText.SelectedAccount : title;
        AccessibleDescription = _detail = detail;
        _selected = selected;
        if (_info != null) _info.Visible = showInfo;
        Measure();
        Invalidate();
    }

    private bool Compact { get; set; }

    /// <summary>三个身份同屏时收紧卡片上下留白，保留完整文字和点击区域。</summary>
    internal void SetCompact(bool compact)
    {
        if (Compact == compact) return;
        Compact = compact;
        Measure();
    }

    /// <summary>按字体和缩放计算卡片高度，让说明按钮贴近标题。</summary>
    private void Measure()
    {
        int width = Math.Max(LogicalToDeviceUnits(110), Width - LogicalToDeviceUnits(_readOnly ? 58 : 86));
        int detail = TextRenderer.MeasureText(_detail, _small, new Size(width, 0), Flags | TextFormatFlags.WordBreak).Height;
        int top = LogicalToDeviceUnits(Compact ? 7 : 14);
        Height = Math.Max(LogicalToDeviceUnits(Compact ? 58 : 78), top * 2 + Font.Height + LogicalToDeviceUnits(5) + detail);
        if (_info != null)
        {
            int offset = TextRenderer.MeasureText(Text, Font, Size.Empty, Flags).Width + LogicalToDeviceUnits(4);
            _info.Location = new Point(LogicalToDeviceUnits(44) + Math.Min(offset, Math.Max(0, width - _info.Width)),
                top + (Font.Height - _info.Height) / 2);
        }
    }

    /// <summary>绘制纸面卡片与选中标记。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        bool hover = Enabled && (Focused && ShowFocusCues || ClientRectangle.Contains(PointToClient(MousePosition)));
        Color ink = !Enabled && !_readOnly ? SystemColors.GrayText :
            _selected == true ? Color.FromArgb(25, 99, 86) : PaperFieldSurface.Ink;
        Color fill = _selected == true ? hover ? Color.FromArgb(211, 229, 211) : Color.FromArgb(228, 236, 222)
            : PaperFieldSurface.RowColor(this, hover, Capture && MouseButtons == MouseButtons.Left);
        PaperFieldSurface.Paint(e.Graphics, this, fill);
        int l = LogicalToDeviceUnits(44), r = LogicalToDeviceUnits(_readOnly ? 14 : 42), top = LogicalToDeviceUnits(Compact ? 7 : 14);
        int width = Math.Max(1, Width - l - r);
        var center = Flags | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(e.Graphics, _symbol, _symbols, new Rectangle(0, 0, l, Height), ink, center);
        if (_selected is bool selected) PaperFieldSurface.PaintRadio(e.Graphics, this, Width - r / 2f, selected);
        else if (!_readOnly) TextRenderer.DrawText(e.Graphics, "\uE76C", _symbols, new Rectangle(Width - r, 0, r, Height), PaperFieldSurface.Brass, center);
        int space = _info?.Visible == true ? _info.Width : 0;
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(l, top, Math.Max(1, width-space), Font.Height), ink,
            Flags | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        int y = top + Font.Height + LogicalToDeviceUnits(5);
        TextRenderer.DrawText(e.Graphics, _detail, _small, new Rectangle(l, y, width, Height-y), ink, Flags | TextFormatFlags.WordBreak);
    }
}
