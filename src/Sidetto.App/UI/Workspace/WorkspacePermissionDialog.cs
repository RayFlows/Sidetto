// 文件职责：显示权限不足的具体账户与目标路径，并在已提权时提供一键授权入口。
namespace Sidetto.App;

internal sealed class WorkspacePermissionDialog : PaperDialog
{
    internal WorkspacePermissionDialog(string target, IReadOnlyList<WorkspaceAccountCheck> missing, bool canGrant)
        : base(Program.DisplayName, UiText.WorkspacePermissionTitle, BuildMessage(target, missing, canGrant),
            width: 460, error: true)
    {
        CanGrant = canGrant;
        if (canGrant) AddAction(UiText.WorkspaceGrantAccess, DialogResult.OK, accent: true);
        var cancel = AddAction(UiText.Cancel, DialogResult.Cancel);
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
    }

    internal bool CanGrant { get; }

    private static string BuildMessage(string target, IReadOnlyList<WorkspaceAccountCheck> missing, bool canGrant)
    {
        string accounts = string.Join("\n", missing.Select(item =>
            $"{item.Account.Account.Qualified} ({item.Account.Role}){(string.IsNullOrWhiteSpace(item.Reason) ? "" : " - " + item.Reason)}"));
        string message = string.Format(UiText.WorkspacePermissionMissing, target, accounts);
        return message + "\n\n" + (canGrant ? UiText.WorkspaceGrantScope : UiText.WorkspaceGrantAdminRequired);
    }
}
