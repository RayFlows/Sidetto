// 文件职责：绑定主桌面和已登记的独立账户，以 Windows SID 核对子会话、凭据和权限变更的归属。
using Sidetto.Core.Sessions;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed record LoginAccount(string Name, string Sid, string Domain)
{
    internal string Qualified => $@"{Domain}\{Name}";
}

/// <summary>管理员身份来自本机实际组成员关系。无法核实时保留登记，禁止拿它当作空位。</summary>
internal sealed record LocalProfile(LoginAccount Account, bool? Administrator)
{
    internal const int Limit = 2;

    /// <summary>创建和更改类型共用上限；更改时排除账户自身。</summary>
    internal static bool Available(IReadOnlyList<LocalProfile> profiles, bool admin, LoginAccount? editing = null) =>
        (editing != null || profiles.Count < Limit) &&
        profiles.All(p => p.Account == editing || p.Administrator == !admin);
}

internal interface ILocalAccounts
{
    LoginAccount Desktop { get; }
    IReadOnlyList<LoginAccount> Registered { get; }
    string? SelectedSid { get; set; }
    bool Exists(string name);
    bool IsAdministrator(LoginAccount account);
    LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credential);
    void SetAdministrator(LoginAccount account, bool enabled);

    /// <summary>系统拒绝时抛出异常。仅当账户已经删除、但登记清理失败时返回 false。</summary>
    bool Delete(LoginAccount account, bool administrator);
    bool Matches(LoginAccount account, SessionId session);
    bool Matches(LoginAccount account, WindowsChildSessionCredentials credential);
}

internal sealed class SessionAccounts(ILocalAccounts local)
{
    internal LoginAccount Desktop => local.Desktop;
    internal IReadOnlyList<LocalProfile> Profiles { get; private set; } = [];
    internal LoginAccount Selected { get; private set; } = local.Desktop;
    internal bool Separate => Selected != Desktop;
    internal bool? Administrator => Profiles.FirstOrDefault(p => p.Account == Selected)?.Administrator;
    internal bool CanCreate => CanAssign(true) || CanAssign(false);
    internal bool CanAssign(bool admin, LoginAccount? editing = null) => !HasSession && Problem == null &&
        LocalProfile.Available(Profiles, admin, editing);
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

    /// <summary>独立核验每个 SID。一个账户失效不阻断另一个已验证的身份。</summary>
    private void ReadProfiles()
    {
        Profiles = local.Registered.Select(account =>
        {
            try { return new LocalProfile(account, local.IsAdministrator(account)); }
            catch (InvalidOperationException) { return new LocalProfile(account, null); }
        }).OrderByDescending(p => p.Administrator).ToArray();
    }

    /// <summary>已有会话优先于上次选择。无法确认归属时，不能按主桌面账户兜底。</summary>
    internal void Refresh(SessionSnapshot parent, SessionSnapshot? child)
    {
        Problem = null;
        HasSession = child != null;
        Existing = SessionStatus.ExistingChildId(child, parent.Id);
        Profiles = [];
        _desktopVerified = !parent.IsChildSession && parent.Id.Value != 0 && local.Matches(Desktop, parent.Id);
        if (!_desktopVerified)
        {
            Problem = UiText.OwnerMismatch;
            return;
        }
        ReadProfiles();
        if (child != null)
        {
            if (Existing == null || child.StateQueryError != null) Problem = UiText.OwnerMismatch;
            else if (local.Matches(Desktop, child.Id)) Selected = Desktop;
            else if (Profiles.FirstOrDefault(p => p.Administrator.HasValue && local.Matches(p.Account, child.Id)) is { } owner)
                Selected = owner.Account;
            else Problem = UiText.OwnerMismatch;
            return;
        }
        string? saved = local.SelectedSid;
        if (saved == null || saved == Desktop.Sid) Selected = Desktop;
        else if (Profiles.FirstOrDefault(p => p.Account.Sid == saved) is { } profile)
        {
            Selected = profile.Account;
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
        if (account != Desktop && !Profiles.Any(p => p.Account == account && p.Administrator.HasValue))
            throw new InvalidOperationException(UiText.LocalChanged);
        local.SelectedSid = account.Sid;
        Selected = account;
        Problem = null;
    }

    /// <summary>创建成功后只对刚登记的 SID 设组。后续操作失败也不删除已创建的账户。</summary>
    internal LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credentials)
    {
        if (HasSession || !_desktopVerified || Problem != null) throw new InvalidOperationException(UiText.SessionBlocked);
        ReadProfiles();
        if (!CanAssign(admin)) throw new InvalidOperationException(UiText.RoleOccupied);
        if (NameError(name) is string error) throw new InvalidOperationException(error);
        if (credentials.UserName != name) throw new InvalidOperationException(UiText.WrongSavedOwner);
        var created = local.Create(name, admin, credentials);
        try
        {
            ReadProfiles();
            if (created.Name != name || created.Sid == Desktop.Sid || !Profiles.Contains(new LocalProfile(created, admin)))
                throw new InvalidOperationException();
        }
        catch (SystemException) { throw new InvalidOperationException(string.Format(UiText.LocalPartial, name)); }
        try { Select(created); }
        catch (InvalidOperationException)
        { throw new InvalidOperationException(string.Format(UiText.LocalCreated, name) + " " + UiText.LocalSelectFailed); }
        return created;
    }

    /// <summary>变更前比对确认时的账户和类型，事后重新查询实际组成员身份。</summary>
    internal void ChangeRole(LoginAccount account, bool admin)
    {
        Require(account, null);
        ReadProfiles();
        if (account == Desktop || Administrator != !admin)
            throw new InvalidOperationException(UiText.LocalChanged);
        if (!CanAssign(admin, account)) throw new InvalidOperationException(UiText.RoleOccupied);
        local.SetAdministrator(account, admin);
        ReadProfiles();
        if (Administrator != admin) throw new InvalidOperationException(UiText.LocalChanged);
    }

    /// <summary>仅删除确认时的独立账户。先绑定它的凭据目标，避免切回主桌面后误清主桌面的密码。</summary>
    internal void Delete(LoginAccount account, bool administrator, AccountVault vault)
    {
        Require(account, null);
        if (!_desktopVerified || !Separate || account.Sid == Desktop.Sid || local.SelectedSid != account.Sid)
            throw new InvalidOperationException(UiText.LocalChanged);
        ReadProfiles();
        if (Administrator != administrator) throw new InvalidOperationException(UiText.LocalChanged);
        var entry = vault.For(this);
        bool unregistered = local.Delete(account, administrator);

        // Windows 已经删除账户。其余步骤相互独立，其中一项失败也要继续清理另外两项。
        Selected = Desktop;
        List<string> issues = [];
        if (unregistered) Profiles = Profiles.Where(p => p.Account != account).ToArray();
        else issues.Add(UiText.LocalRegistrationLeft);
        try { entry.Delete(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { issues.Add(UiText.LocalCredentialLeft); }
        try { local.SelectedSid = Desktop.Sid; }
        catch (InvalidOperationException) { issues.Add(UiText.LocalSelectFailed); }
        if (issues.Count != 0)
            throw new InvalidOperationException(UiText.LocalDeleted + "\n" + string.Join("\n", issues));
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
