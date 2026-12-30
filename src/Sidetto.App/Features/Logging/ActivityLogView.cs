/*
 * 文件名称：ActivityLogView.cs
 * 文件职责：显示只读的分级活动记录，保留原生文本选择、键盘复制与滚动能力。
 * 光标约定：RichEdit 获得焦点后关闭插入光标的显示，选择及复制仍由系统处理。
 */
using System.Text;

namespace Sidetto.App;

internal sealed class ActivityLogView : PaperTextView
{
    private readonly record struct Entry(string Text, LogLevel Level, Color Color);
    private readonly Queue<Entry> _history = new();
    private readonly Queue<int> _entryLengths = new();
    internal LogLevel? Filter { get; private set; }
    private bool _tailPending;

    /// <summary>只在用户明确查看本次失败时定位。找不到已淘汰的记录时回到末尾，不匹配其他编号。</summary>
    internal void RevealError(ConnectionAttempt? attempt)
    {
        _tailPending = false;
        string text = Text;
        int index = attempt.HasValue ? text.LastIndexOf($"{attempt} · ", StringComparison.Ordinal) : -1;
        if (index < 0) Select(TextLength, 0);
        else Select(index, $"#{attempt?.Id}".Length);
        ScrollToCaret();
    }

    /// <summary>切换筛选时一次性替换正文，连续同色记录合并着色，不为每条消息滚动和重绘。</summary>
    internal bool SetFilter(LogLevel? filter)
    {
        if (Filter == filter) return false;
        Filter = filter;
        _entryLengths.Clear();
        var text = new StringBuilder();
        var runs = new List<(int Start, Color Color)>();
        foreach (var entry in _history)
        {
            if (filter != null && entry.Level != filter) continue;
            if (runs.Count == 0 || runs[^1].Color != entry.Color)
                runs.Add((text.Length, entry.Color));
            text.Append(entry.Text);
            _entryLengths.Enqueue(entry.Text.Length);
        }
        Text = text.ToString();
        for (int i = 0; i < runs.Count; i++)
        {
            int end = i + 1 < runs.Count ? runs[i + 1].Start : TextLength;
            Select(runs[i].Start, end - runs[i].Start);
            SelectionColor = runs[i].Color;
        }
        Select(TextLength, 0);
        RestoreSelection(0, 0);
        return true;
    }

    /// <summary>按严重程度选择纸面主题颜色。两种布局使用相同的记录上限、选区和淘汰规则。</summary>
    internal void AppendEntry(string line, LogLevel level) => AppendEntry(line, level switch
    {
        LogLevel.Warning => Color.FromArgb(131, 81, 16),
        LogLevel.Error => Color.FromArgb(153, 46, 40),
        _ => Color.FromArgb(43, 86, 86),
    }, level);

    /// <summary>只删除和插入能通过当前筛选的记录。选区随淘汰的字符平移，保留仍可复制的部分。</summary>
    internal void AppendEntry(string line, Color color, LogLevel level = LogLevel.Info)
    {
        // RichEdit 会合并 CRLF 并在 NUL 处截断；只规范化显示副本，避免切换筛选后后续记录错位。
        var entry = new Entry(line.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '␀') + "\n", level, color);
        bool evict = false;
        if (_history.Count == ActivityLogStore.VisibleEntries)
        {
            var oldest = _history.Dequeue();
            evict = Filter == null || oldest.Level == Filter;
        }
        _history.Enqueue(entry);
        bool append = Filter == null || Filter == level;
        if (!evict && !append) return;
        int start = SelectionStart, length = SelectionLength;
        if (evict)
        {
            int removed = _entryLengths.Dequeue();
            Select(0, removed);
            // 只读 RichEdit 忽略空的 SelectedText，用空的富文本片段替换同一选区。
            SelectedRtf = @"{\rtf1\ansi }";
            int survivingEnd = Math.Max(0, start + length - removed);
            start = Math.Max(0, start - removed);
            length = survivingEnd - start;
        }
        Select(TextLength, 0);
        if (append)
        {
            int previous = TextLength;
            SelectionColor = color;
            SelectedText = entry.Text;
            _entryLengths.Enqueue(TextLength - previous);
        }
        RestoreSelection(start, length);
    }

    /// <summary>完成一轮正文修改后只恢复一次选区或跟随末尾。隐藏期间推迟滚动。</summary>
    private void RestoreSelection(int start, int length)
    {
        ClearUndo();
        _tailPending = false;
        if (length > 0) Select(start, length);
        else if (Visible) ScrollToCaret();
        else _tailPending = true;
    }

    /// <summary>折叠侧栏时 RichEdit 的旧滚动位置可能超出重新换行后的正文。等侧栏排好尺寸再显示最新记录。</summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible || !_tailPending || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (IsDisposed || !Visible || !_tailPending) return;
            _tailPending = false;
            if (SelectionLength == 0)
            {
                Select(Math.Max(0, TextLength - 1), 0);
                ScrollToCaret();
            }
        });
    }

}
