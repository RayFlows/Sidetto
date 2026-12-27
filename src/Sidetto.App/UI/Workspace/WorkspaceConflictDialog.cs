// 文件职责：以纸面设置列表列出冲突项和可选处理方式，默认跳过并聚焦取消。
namespace Sidetto.App;

internal sealed class WorkspaceConflictDialog : PaperDialog
{
    private readonly SettingsActionRow _skip, _overwrite, _rename;
    private WorkspaceConflictChoice _choice = WorkspaceConflictChoice.Skip;

    internal WorkspaceConflictDialog(IReadOnlyList<WorkspaceConflict> conflicts)
        : base(Program.DisplayName, UiText.WorkspaceConflictTitle, CanOverwrite(conflicts) ?
            UiText.WorkspaceConflictBody : UiText.WorkspaceBatchConflictBody, width: 460)
    {
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = new Padding(0, 10, 0, 0), BackColor = BackColor,
        };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        string lines = string.Join(Environment.NewLine, conflicts.Select(conflict =>
            $"{conflict.RelativePath}  [{KindLabel(conflict.Kind)}]"));
        var text = new PaperTextView
        {
            Text = lines, Font = Font, ForeColor = PaperFieldSurface.Ink,
            AccessibleName = UiText.WorkspaceConflictTitle, TabStop = true,
        };
        options.Controls.Add(new PaperTextFrame(text) { Height = 116, Margin = new Padding(0, 0, 0, 8) }, 0, 0);
        var choices = new SettingsList(topGap: 0);
        _skip = Choice(UiText.WorkspaceConflictSkip, WorkspaceConflictChoice.Skip, true);
        _overwrite = Choice(UiText.WorkspaceConflictOverwrite, WorkspaceConflictChoice.Overwrite, false);
        _overwrite.Enabled = CanOverwrite(conflicts);
        _rename = Choice(UiText.WorkspaceConflictRename, WorkspaceConflictChoice.Rename, false);
        choices.AddRow(_skip);
        choices.AddRow(_overwrite);
        choices.AddRow(_rename);
        options.Controls.Add(choices, 0, 1);
        AddOptions(options);

        var continueButton = AddAction(UiText.WorkspaceConflictContinue, DialogResult.OK, accent: true);
        var cancel = AddAction(UiText.Cancel, DialogResult.Cancel);
        continueButton.Click += (_, _) => ContinueRequested = true;
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
    }

    internal bool ContinueRequested { get; private set; }
    internal WorkspaceConflictChoice SelectedChoice => _choice;
    internal SettingsActionRow SkipOption => _skip;
    internal SettingsActionRow OverwriteOption => _overwrite;
    internal SettingsActionRow RenameOption => _rename;

    /// <summary>一个选择适用于整批；不同来源的同名文件和配置目录只能跳过或另存。</summary>
    private static bool CanOverwrite(IReadOnlyList<WorkspaceConflict> conflicts) =>
        !conflicts.Any(item => item.Kind is WorkspaceConflictKind.Batch or WorkspaceConflictKind.Reserved);

    private SettingsActionRow Choice(string text, WorkspaceConflictChoice choice, bool selected) =>
        new(text, Font, (_, _) => Select(choice), selected: selected);

    private void Select(WorkspaceConflictChoice choice)
    {
        if (choice == WorkspaceConflictChoice.Overwrite && !_overwrite.Enabled) return;
        _choice = choice;
        _skip.SetSelected(choice == WorkspaceConflictChoice.Skip);
        _overwrite.SetSelected(choice == WorkspaceConflictChoice.Overwrite);
        _rename.SetSelected(choice == WorkspaceConflictChoice.Rename);
    }

    private static string KindLabel(WorkspaceConflictKind kind) => kind switch
    {
        WorkspaceConflictKind.Batch => UiText.WorkspaceConflictKindBatch,
        WorkspaceConflictKind.Reserved => UiText.WorkspaceConflictKindReserved,
        WorkspaceConflictKind.FileExists => UiText.WorkspaceConflictKindFileExists,
        WorkspaceConflictKind.DirectoryExists => UiText.WorkspaceConflictKindDirectoryExists,
        WorkspaceConflictKind.FileVsDirectory => UiText.WorkspaceConflictKindFileVsDirectory,
        _ => UiText.WorkspaceConflictKindDirectoryVsFile,
    };
}
