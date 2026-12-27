// 文件职责：主桌面两个账户页和子会话助手共用启动项分组、排序及只读项展开。清单不读写系统登记。
namespace Sidetto.App;

internal sealed class StartupAppList : TableLayoutPanel
{
    private readonly PaperScrollPage _page;
    private readonly Font _title, _caption;
    private readonly ToolTip _hints;
    private readonly Action<StartupAppRow> _change;
    internal bool Expanded { get; private set; }

    /// <summary>调用方负责提供经核验的清单和操作入口。展开状态只属于本页，不跨账户共用。</summary>
    internal StartupAppList(PaperScrollPage page, Font title, Font caption, ToolTip hints,
        Action<StartupAppRow> change, bool expanded = false)
    {
        _page = page;
        _title = title;
        _caption = caption;
        _hints = hints;
        _change = change;
        Expanded = expanded;
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    /// <summary>只按显示名排序，保留每项的原始对象和快照编号。托管项即使后来受限也留在前面，便于还原。</summary>
    internal void Render(IEnumerable<StartupEntry>? entries, Func<int, Task<Bitmap?>>? readIcon = null)
    {
        var position = _page.CapturePosition();
        SuspendLayout();
        try
        {
            while (Controls.Count > 0) Controls[0].Dispose();
            if (entries == null) return;
            var items = entries.Select((item, index) => (Entry: item, Icon: readIcon == null ? null :
                    (Func<Task<Bitmap?>>)(() => readIcon(index))))
                .OrderBy(item => item.Entry.DisplayName ?? item.Entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var editable = new SettingsList();
            editable.SuspendLayout();
            Controls.Add(editable);
            foreach (var item in items.Where(item => item.Entry.ReadOnlyReason == null || item.Entry.Blocked))
                editable.AddRow(new StartupAppRow(item.Entry, _title, _caption, _hints, _change, item.Icon));
            editable.ResumeLayout(true);
            if (editable.RowCount == 0) Controls.Add(SettingsCaption.Footnote(UiText.NoEditableItems, _caption));
            var readOnly = items.Where(item => item.Entry.ReadOnlyReason != null && !item.Entry.Blocked).ToArray();
            if (readOnly.Length > 0) AddReadOnlyGroup(readOnly);
        }
        finally
        {
            ResumeLayout(true);
            PerformLayout();
            _page.RestorePosition(position);
        }
    }

    /// <summary>展开时才创建只读行。收起时只释放这组控件，已回读的开关、图标和点击绑定都不变。</summary>
    private void AddReadOnlyGroup((StartupEntry Entry, Func<Task<Bitmap?>>? Icon)[] items)
    {
        var group = new SettingsList();
        group.SuspendLayout();
        Controls.Add(group);
        string text = Expanded ? UiText.HideReadOnly : string.Format(UiText.ShowReadOnly, items.Length);
        group.AddRow(new SettingsActionRow(text, _title, (_, _) =>
        {
            var position = _page.CapturePosition();
            SuspendLayout();
            try
            {
                Expanded = !Expanded;
                group.Dispose();
                AddReadOnlyGroup(items);
            }
            finally
            {
                ResumeLayout(true);
                _page.RestorePosition(position);
            }
        }, disclosure: !Expanded));
        if (Expanded)
            foreach (var item in items)
                group.AddRow(new StartupAppRow(item.Entry, _title, _caption, _hints, _ => { }, item.Icon));
        group.ResumeLayout(true);
    }
}
