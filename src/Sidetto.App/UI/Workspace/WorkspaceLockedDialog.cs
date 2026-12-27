// 文件职责：列出被占用的工作区文件，让用户选择重试、不迁移直接切换或取消。
namespace Sidetto.App;

internal enum WorkspaceLockedChoice { Cancel, Retry, SwitchOnly }

internal sealed class WorkspaceLockedDialog : PaperDialog
{
    private readonly WorkspaceLockedChoice _allowSwitchOnly;

    internal WorkspaceLockedDialog(IReadOnlyList<WorkspaceLockedFile> files, bool allowSwitchOnly = true)
        : base(Program.DisplayName, UiText.WorkspaceLockedTitle, BuildMessage(files), width: 460, error: true)
    {
        _allowSwitchOnly = allowSwitchOnly ? WorkspaceLockedChoice.SwitchOnly : WorkspaceLockedChoice.Cancel;
        var retry = AddAction(UiText.WorkspaceLockedRetry, DialogResult.OK, accent: true);
        PaperCommandButton? switchOnly = allowSwitchOnly ? AddAction(UiText.WorkspaceSwitchOnly, DialogResult.Yes) : null;
        var cancel = AddAction(UiText.Cancel, DialogResult.Cancel);
        retry.Click += (_, _) => Choice = WorkspaceLockedChoice.Retry;
        if (switchOnly != null) switchOnly.Click += (_, _) => Choice = WorkspaceLockedChoice.SwitchOnly;
        cancel.Click += (_, _) => Choice = WorkspaceLockedChoice.Cancel;
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
    }

    internal WorkspaceLockedChoice Choice { get; private set; } = WorkspaceLockedChoice.Cancel;
    internal bool AllowsSwitchOnly => _allowSwitchOnly == WorkspaceLockedChoice.SwitchOnly;

    private static string BuildMessage(IReadOnlyList<WorkspaceLockedFile> files)
    {
        string lines = string.Join("\n", files.Select(file =>
            $"{file.Path}{(file.Processes.Count == 0 ? "" : "  [" + string.Join(", ", file.Processes) + "]")}"));
        return string.Format(UiText.WorkspaceLockedBody, lines);
    }
}
