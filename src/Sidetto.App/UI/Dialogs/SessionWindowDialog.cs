// 文件职责：关闭连接窗口时解释三种行为，默认保留连接。取消不改变当前窗口和下次偏好。
namespace Sidetto.App;

internal sealed class SessionWindowDialog : PaperDialog
{
    private readonly CheckBox? _remember;

    /// <summary>只有已核验的桌面才显示注销入口；登录、解锁和重连期间保留任务栏入口。</summary>
    internal SessionWindowDialog(SessionWindowTarget target) : base(Program.DisplayName, UiText.SessionCloseTitle,
        Describe(target), width: 500)
    {
        if (target.CanHide)
        {
            _remember = new CheckBox { Text = UiText.SessionCloseRemember, AutoSize = true, Margin = new(0, 12, 0, 0) };
            AddOptions(_remember);
        }
        var keep = AddAction(target.CanHide ? UiText.SessionHide : UiText.SessionMinimize, DialogResult.OK, accent: true);
        if (target.CanDisconnect) AddAction(UiText.Disconnect, DialogResult.No);
        if (target.CanSignOut) AddAction(UiText.SignOutChild, DialogResult.Yes).ForeColor = Color.FromArgb(137, 65, 52);
        CancelButton = AddAction(UiText.Cancel, DialogResult.Cancel);
        AcceptButton = keep;
        ActiveControl = keep;
    }

    /// <summary>只说明本次实际可用的选项。注销指向子会话，不涉及删除账户。</summary>
    private static string Describe(SessionWindowTarget target)
    {
        var lines = new List<string> { target.CanHide ? UiText.SessionHideHint : UiText.SessionMinimizeHint };
        if (target.CanDisconnect) lines.Add(UiText.SessionDisconnectHint);
        if (target.CanSignOut) lines.Add(string.Format(UiText.SessionSignOutHint, target.Account!.Name));
        return string.Join("\n\n", lines);
    }

    /// <summary>Esc、标题栏关闭和取消按钮都只撤销本次选择。</summary>
    internal SessionWindowChoice Choice(DialogResult result) => result switch
    {
        DialogResult.OK => new(SessionWindowAction.Hide, _remember?.Checked == true),
        DialogResult.No => new(SessionWindowAction.Disconnect, _remember?.Checked == true),
        DialogResult.Yes => new(SessionWindowAction.SignOut, _remember?.Checked == true),
        _ => default
    };
}
