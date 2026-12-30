// 文件职责：给两种账户的子会话分别显示兼容性提示。只在需要提醒时提供键盘和悬停入口。
namespace Sidetto.App;

internal sealed class SessionSupportIndicator : Label
{
    internal bool NeedsReview { get; private set; }
    private readonly PaperInfoHint _hint;
    private readonly string _note;
    private readonly Font _textFont, _symbolFont;
    private Label _caption = null!;
    private Label _value = null!;

    /// <summary>说明气泡与设置页共用，左侧图标朝行内展开。读取系统信息时先不作判断。</summary>
    internal SessionSupportIndicator(Font font, Font symbolFont, string note, string? linkText = null, Action? openLink = null)
    {
        Font = _textFont = font;
        _symbolFont = symbolFont;
        Dock = DockStyle.Fill;
        TextAlign = ContentAlignment.MiddleCenter;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.Selectable, true);
        _note = note;
        _hint = new PaperInfoHint(this, font, note, linkText, openLink, tipAtLeft: true) { Enabled = false };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Space or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape) _hint.Close(); else _hint.ShowBubble(true);
        };
    }

    /// <summary>图标和标题共用说明。右侧文字保留可访问的状态名称。</summary>
    internal void BindRow(Label caption, Label value)
    {
        _caption = caption;
        _value = value;
        _value.Text = UiText.Loading;
        _hint.BindHover(caption);
    }

    /// <summary>兼容性只分两档。黄色提示可用键盘打开，不计入阻止连接的环境故障。</summary>
    internal void Apply(bool supported)
    {
        _hint.Close();
        NeedsReview = _hint.Enabled = TabStop = !supported;
        Font = supported ? _textFont : _symbolFont;
        Text = supported ? "✓" : "\uE7BA";
        ForeColor = supported ? Color.FromArgb(100, 140, 108) : Color.FromArgb(156, 109, 26);
        _value.Text = supported ? UiText.SessionSupported : UiText.SessionMayNotWork;
        AccessibleName = string.Format(UiText.Detail, _caption.Text, _value.Text);
        AccessibleDescription = _value.AccessibleDescription = supported ? null : _note;
        AccessibleRole = supported ? AccessibleRole.Graphic : AccessibleRole.PushButton;
        _caption.Cursor = Cursor = supported ? Cursors.Default : Cursors.Help;
    }

    /// <summary>释放气泡及其计时器，字体由所属窗体统一持有。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _hint.Dispose();
        base.Dispose(disposing);
    }
}
