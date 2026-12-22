// 文件职责：绑定主桌面和一个独立账户，以 Windows SID 核对子会话、凭据和权限变更的归属。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed record LoginAccount(string Name, string Sid, string Domain)
{
    internal string Qualified => $@"{Domain}\{Name}";
}

internal interface ILocalAccounts
{
    LoginAccount Desktop { get; }
    LoginAccount? Registered { get; }
    string? SelectedSid { get; set; }
    bool Exists(string name);
    bool IsAdministrator(LoginAccount account);
    void Create(string name, WindowsChildSessionCredentials credential);
    void SetAdministrator(LoginAccount account, bool enabled);
    bool Matches(LoginAccount account, SessionId session);
    bool Matches(LoginAccount account, WindowsChildSessionCredentials credential);
}

internal sealed class SessionAccounts(ILocalAccounts local)
{
    internal LoginAccount Desktop => local.Desktop;
    internal LoginAccount? Own { get; private set; }
    internal LoginAccount Selected { get; private set; } = local.Desktop;
    internal bool Separate => Selected != Desktop;
    internal bool? Administrator { get; private set; }
    internal string? Problem { get; private set; }
    private bool _desktopVerified;
    internal bool HasSession { get; private set; }
    internal SessionId? Existing { get; private set; }
    internal bool UnsafeTarget => Problem != null || Separate;

    /// <summary>名称只用于显示和传给 Windows，不能用来接管已有账户。</summary>
    internal string? NameError(string name)
    {
        if (name.Length is < 1 or > 20 || name.Trim() != name || name.EndsWith('.') ||
            name.Any(ch => char.IsControl(ch) || "\"/\\[]:;|=,+*?<>@".Contains(ch))) return UiText.InvalidLocalName;
        return name.Equals(Desktop.Name, StringComparison.OrdinalIgnoreCase) || local.Exists(name) ? UiText.LocalNameTaken : null;
    }

    /// <summary>已有会话优先于上次选择。无法确认归属时，不能按主桌面账户兜底。</summary>
    internal void Refresh(SessionSnapshot parent, SessionSnapshot? child)
    {
        Problem = null;
        HasSession = child != null;
        Existing = SessionStatus.ExistingChildId(child, parent.Id);
        Administrator = null;
        Own = local.Registered;
        _desktopVerified = !parent.IsChildSession && parent.Id.Value != 0 && local.Matches(Desktop, parent.Id);
        if (!_desktopVerified)
        {
            Problem = UiText.OwnerMismatch;
            return;
        }
        if (Own != null)
        {
            try { Administrator = local.IsAdministrator(Own); }
            catch (InvalidOperationException) { /* 允许无子会话时明确切回主桌面。 */ }
        }
        if (child != null)
        {
            if (Existing == null || child.StateQueryError != null) Problem = UiText.OwnerMismatch;
            else if (local.Matches(Desktop, child.Id)) Selected = Desktop;
            else if (Own != null && Administrator != null && local.Matches(Own, child.Id)) Selected = Own;
            else Problem = UiText.OwnerMismatch;
            return;
        }
        string? saved = local.SelectedSid;
        if (saved == null || saved == Desktop.Sid) Selected = Desktop;
        else if (Own != null && saved == Own.Sid)
        {
            Selected = Own;
            if (Administrator == null) Problem = UiText.LocalChanged;
        }
        else Problem = UiText.LocalChanged;
    }

    /// <summary>在需要凭据、重连和注销的最后一步，重新确认账户和原会话编号。</summary>
    internal void Require(LoginAccount account, SessionId? session)
    {
        if (Problem != null || Selected != account || Existing != session || HasSession != session.HasValue)
            throw new InvalidOperationException(Problem ?? UiText.OwnerMismatch);
    }

    /// <summary>未登录时才能更换账户，原账户失效时允许主动切回主桌面。</summary>
    internal void Select(LoginAccount account)
    {
        if (HasSession || !_desktopVerified) throw new InvalidOperationException(Problem ?? UiText.SessionBlocked);
        if (account != Desktop && (account != Own || Administrator == null)) throw new InvalidOperationException(UiText.LocalChanged);
        local.SelectedSid = account.Sid;
        Selected = account;
        Problem = null;
    }

    /// <summary>创建成功后只对刚登记的 SID 设组。后续操作失败也不删除已创建的账户。</summary>
    internal LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credentials)
    {
        if (HasSession || Problem != null || local.Registered != null) throw new InvalidOperationException(UiText.SessionBlocked);
        if (NameError(name) is string error) throw new InvalidOperationException(error);
        local.Create(name, credentials);
        try
        {
            Own = local.Registered ?? throw new InvalidOperationException();
            if (Own.Name != name || Own.Sid == Desktop.Sid) throw new InvalidOperationException();
            if (admin) local.SetAdministrator(Own, true);
            Administrator = local.IsAdministrator(Own);
            if (Administrator != admin) throw new InvalidOperationException();
        }
        catch (SystemException) { throw new InvalidOperationException(string.Format(UiText.LocalPartial, name)); }
        try { Select(Own); }
        catch (InvalidOperationException)
        { throw new InvalidOperationException(string.Format(UiText.LocalCreated, name) + " " + UiText.LocalSelectFailed); }
        return Own;
    }

    /// <summary>变更前比对确认时的账户和类型，事后重新查询实际组成员身份。</summary>
    internal void ChangeRole(LoginAccount account, bool admin)
    {
        Require(account, null);
        if (account != Own || account == Desktop || local.Registered != account || local.IsAdministrator(account) == admin)
            throw new InvalidOperationException(UiText.LocalChanged);
        local.SetAdministrator(account, admin);
        Administrator = local.IsAdministrator(account);
        if (Administrator != admin) throw new InvalidOperationException(UiText.LocalChanged);
    }

    /// <summary>拒绝来自其他身份的旧条目，连同已读出的密码一起释放。</summary>
    internal WindowsChildSessionCredentials? Check(WindowsChildSessionCredentials? value)
    {
        if (value == null) return null;
        try
        {
            if (Problem != null || !local.Matches(Selected, value)) throw new InvalidOperationException(UiText.WrongSavedOwner);
            return value;
        }
        catch { value.Dispose(); throw; }
    }
}
