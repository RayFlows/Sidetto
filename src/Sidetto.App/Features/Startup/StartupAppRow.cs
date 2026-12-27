/*
 * 文件职责：在启动项抽屉中绘制应用图标、名称、来源和独立开关。
 * 交互约定：可编辑行沿用原生 CheckBox 的鼠标与键盘操作。只读行显示原因，
 * 不放置会让用户误以为能切换的开关。图标由本行持有并在销毁时释放。
 */
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;

namespace Sidetto.App;

internal sealed class StartupAppRow : CheckBox
{
    // 下一次点击必须以最近一次 Windows 回读的登记为准。
    internal StartupEntry Entry { get; private set; }

    /// <summary>在重新允许点击前同步登记与开关状态。</summary>
    internal void ApplyReadback(StartupEntry entry)
    {
        Entry = entry;
        Checked = !entry.Blocked;
    }

    private readonly Font _caption;
    private static readonly SemaphoreSlim IconReaders = new(2);
    private Func<Task<Bitmap?>>? _pendingIcon;
    private Bitmap? _icon;
    private readonly string _description;
    private string _wrappedTitle = "";
    private string _wrappedDetail = "";
    private int _measuredWidth, _measuredDpi, _measuredHeight;
    private Font? _measuredFont;
    private readonly bool _editable;
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    /// <summary>用实际登记建立整行开关。名称与说明独占文字列，字号放大后增加行高。</summary>
    internal StartupAppRow(StartupEntry item, Font title, Font caption, ToolTip hints, Action<StartupAppRow> clicked,
        Func<Task<Bitmap?>>? readIcon = null)
    {
        Entry = item;
        Text = item.DisplayName ?? item.Name;
        Font = title;
        _caption = caption;
        _editable = item.Fingerprint != null && (item.ReadOnlyReason == null || item.Blocked);
        _description = Describe(item);
        string appBehavior = UiText.RepeatUnknown;
        string detail = item.Source is "Startup" or "CommonStartup" ? UiText.StartupFolder : item.Detail;
        hints.SetToolTip(this, $"{item.Name}\n{detail}\n{_description}\n{appBehavior}");
        _pendingIcon = readIcon ?? (item.IconPath is { } path ? () => Task.Run(() => StartupIcon.Read(path)) : null);
        AccessibleName = Text;
        AccessibleDescription = $"{_description}\n{appBehavior}";
        AccessibleRole = _editable ? AccessibleRole.CheckButton : AccessibleRole.StaticText;
        AutoCheck = false;
        AutoSize = true;
        TabStop = _editable;
        Cursor = _editable ? Cursors.Hand : Cursors.Default;
        Checked = !item.Blocked;
        DoubleBuffered = true;
        ResizeRedraw = true;
        if (_editable) Click += (_, _) => clicked(this);
    }

    /// <summary>逐行显示系统登记状态、操作限制和同一任务的重复触发策略。子会话开关独立于 Windows 状态。</summary>
    private static string Describe(StartupEntry item)
    {
        string source = item.Source switch
        {
            "CurrentUser" => UiText.UserRun, "LocalMachine" => UiText.MachineRun, "Startup" => UiText.UserStartup,
            "CommonStartup" => UiText.SharedStartup, "Task" => UiText.ScheduledLogon, "Package" => UiText.PackageStartup, _ => item.Detail
        };
        string state = item.WindowsEnabled switch { true => UiText.WindowsEnabled, false => UiText.WindowsDisabled, null => UiText.WindowsUnknown };
        var lines = new List<string> { $"{source} · {state}" };
        if (item.ReadOnlyReason != null)
        {
            bool canRestore = item.Blocked && item.Fingerprint != null;
            lines.Add($"{(canRestore ? UiText.RestoreOnly : UiText.ReadOnly)} · {item.ReadOnlyReason}");
        }
        if (item.Source == "Task")
        {
            lines.Add(item.RepeatPolicy switch
            {
                StartupRepeatPolicy.IgnoreNew => UiText.TaskIgnore,
                StartupRepeatPolicy.Parallel => UiText.TaskParallel,
                StartupRepeatPolicy.Queue => UiText.TaskQueue,
                StartupRepeatPolicy.StopExisting => UiText.TaskStop,
                _ => UiText.RepeatPolicyUnknown
            });
        }
        return string.Join('\n', lines);
    }

    /// <summary>文字区域两侧分别预留图标和滑块位置，只读行把右侧空间还给文字。</summary>
    private Rectangle TextArea()
    {
        Rectangle area = PaperFieldSurface.Content(this);
        int indent = LogicalToDeviceUnits(36);
        return new(area.Left + indent, 0, Math.Max(1, area.Width - indent - (_editable ? LogicalToDeviceUnits(44) : 0)), Height);
    }

    /// <summary>由表格在分配行空间前按列宽询问首选高度，避免用临时窄列的高度留出多余空白。</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        if (_caption == null) return base.GetPreferredSize(proposedSize);
        int width = proposedSize.Width is > 1 and < int.MaxValue ? proposedSize.Width : Math.Max(Width, LogicalToDeviceUnits(120));
        int inset = 2 * LogicalToDeviceUnits(PaperFieldSurface.TextInset) + LogicalToDeviceUnits(36)
            + (_editable ? LogicalToDeviceUnits(44) : 0);
        return new Size(width, MeasureTextHeight(Math.Max(1, width - inset)));
    }

    /// <summary>布局与绘制共享当前文字列的测量，不在尺寸回调中改写控件高度。</summary>
    private int MeasureTextHeight(int width)
    {
        if (width == _measuredWidth && _measuredDpi == DeviceDpi && _measuredFont == Font) return _measuredHeight;
        var limit = new Size(width, int.MaxValue);
        _wrappedTitle = WrapIdentifiers(Text, Font, limit.Width);
        _wrappedDetail = string.Join('\n', _description.Split('\n').Select(line => WrapIdentifiers(line, _caption, limit.Width)));
        int height = TextRenderer.MeasureText(_wrappedTitle, Font, limit, Wrap).Height
            + TextRenderer.MeasureText(_wrappedDetail, _caption, limit, Wrap).Height + LogicalToDeviceUnits(15);
        _measuredWidth = width;
        _measuredDpi = DeviceDpi;
        _measuredFont = Font;
        return _measuredHeight = Math.Max(LogicalToDeviceUnits(50), height);
    }

    /// <summary>原生换行不会拆开超长产品名和账户编号。仅对超过整列宽度的单词按文字元素拆行。</summary>
    private static string WrapIdentifiers(string text, Font font, int width)
    {
        const TextFormatFlags single = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var output = new List<string>();
        foreach (var word in text.Split(' '))
        {
            if (TextRenderer.MeasureText(word, font, Size.Empty, single).Width <= width) { output.Add(word); continue; }
            var parts = new List<string>();
            var line = new StringBuilder();
            var letters = StringInfo.GetTextElementEnumerator(word);
            while (letters.MoveNext())
            {
                string next = letters.GetTextElement();
                if (line.Length != 0 && TextRenderer.MeasureText(line.ToString() + next, font, Size.Empty, single).Width > width)
                { parts.Add(line.ToString()); line.Clear(); }
                line.Append(next);
            }
            parts.Add(line.ToString());
            output.Add(string.Join("\n", parts));
        }
        return string.Join(" ", output);
    }

    /// <summary>绘制与侧栏一致的纸色行，左图标与右侧开关相对整行垂直居中。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var surface = e.Graphics;
        PaperFieldSurface.Paint(surface, this, _editable ? PaperFieldSurface.RowColor(this, Focused && ShowFocusCues) : PaperFieldSurface.Paper);
        Rectangle body = PaperFieldSurface.Content(this), area = TextArea();
        MeasureTextHeight(area.Width);
        int icon = LogicalToDeviceUnits(26);
        surface.InterpolationMode = InterpolationMode.HighQualityBicubic;
        Rectangle iconBox = new(body.Left, (Height - icon) / 2, icon, icon);
        if (_icon != null) surface.DrawImage(_icon, iconBox);
        else
        {
            surface.DrawIcon(SystemIcons.Application, iconBox);
            if (_pendingIcon is { } read)
            {
                _pendingIcon = null;
                _ = ReadIconAsync(read);
            }
        }
        int titleHeight = TextRenderer.MeasureText(_wrappedTitle, Font, new Size(area.Width, int.MaxValue), Wrap).Height;
        int top = LogicalToDeviceUnits(6);
        TextRenderer.DrawText(surface, _wrappedTitle, Font, new Rectangle(area.X, top, area.Width, titleHeight), PaperFieldSurface.Ink, Wrap);
        top += titleHeight + LogicalToDeviceUnits(2);
        TextRenderer.DrawText(surface, _wrappedDetail, _caption, new Rectangle(area.X, top, area.Width, Math.Max(1, Height - top)), PaperFieldSurface.Brass, Wrap);
        if (_editable) SettingsSwitch.DrawTrack(surface, this, body.Right, Checked);
    }

    /// <summary>只为实际绘制的行读取本地图标，限制并行读盘。切页或折叠后丢弃迟到的图像。</summary>
    private async Task ReadIconAsync(Func<Task<Bitmap?>> read)
    {
        await IconReaders.WaitAsync();
        try
        {
            if (IsDisposed || Disposing) return;
            var icon = await read();
            if (icon == null) return;
            if (IsDisposed || Disposing) { icon.Dispose(); return; }
            _icon = icon;
            Invalidate();
        }
        finally { IconReaders.Release(); }
    }

    /// <summary>分组折叠、刷新或离开页面时释放当前行的图像。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon?.Dispose();
        base.Dispose(disposing);
    }
}
