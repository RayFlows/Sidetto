// 文件职责：通过本机 Windows API 管理独立账户。远程登录分组必须另行确认，不更改登录策略或远程桌面服务。
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class WindowsLocalAccounts(string settingsKey) : ILocalAccounts, IRemoteLogon
{
    public LoginAccount Desktop { get; } = CurrentIdentity();
    internal string SettingsKey => settingsKey;
    private const string Registration = Sidetto.SessionIdentity.ChildSessionProof.Registration;
    private const string Preference = "ChildAccountSid";
    private static readonly Lazy<string> Admins = new(() => Group(WellKnownSidType.BuiltinAdministratorsSid));
    private static readonly Lazy<string> Users = new(() => Group(WellKnownSidType.BuiltinUsersSid));

    /// <summary>用受管理员保护的登记区标识本应用创建的账户，不接受用户偏好指定任意提权目标。</summary>
    public IReadOnlyList<LoginAccount> Registered
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(Registration);
            return ParseRegistration(Desktop.Sid, key?.GetValue(Desktop.Sid));
        }
    }

    /// <summary>兼容原先的一对 SID、用户名；第二个账户追加一对，不从用户偏好推断归属。</summary>
    internal static IReadOnlyList<LoginAccount> ParseRegistration(string owner, object? value)
    {
        if (value == null) return [];
        if (value is not string[] entries || !Sidetto.SessionIdentity.ChildSessionProof.ValidPairs(owner, entries))
            throw new InvalidOperationException(UiText.LocalChanged);
        var accounts = new List<LoginAccount>();
        for (int i = 0; i < entries.Length; i += 2)
            accounts.Add(new(entries[i + 1], entries[i], Environment.MachineName));
        return accounts;
    }

    public string? SelectedSid
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(settingsKey);
            return key?.GetValue(Preference) as string;
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(settingsKey);
                key.SetValue(Preference, value ?? Desktop.Sid);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { throw new InvalidOperationException(UiText.LocalSelectFailed); }
        }
    }

    /// <summary>识别当前 Windows 令牌；另行核对宿主所在桌面的登录者，拒绝以其他管理员身份运行。</summary>
    private static LoginAccount CurrentIdentity()
    {
        using var current = WindowsIdentity.GetCurrent();
        string[] parts = current.Name.Split('\\', 2);
        if (current.User == null || parts.Length != 2) throw new InvalidOperationException(UiText.UserUnknown);
        return new(parts[1], current.User.Value, parts[0]);
    }

    /// <summary>按 WTS 报告的域和用户名检查会话，不把另一个域里的同名用户认作本机用户。</summary>
    public bool Matches(LoginAccount account, SessionId session) =>
        string.Equals(ReadWts(session, 5), account.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ReadWts(session, 7), account.Domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>兼容旧版用户名、域和 Microsoft 账户别名，只有同一 SID 才允许复用。</summary>
    public bool Matches(LoginAccount account, WindowsChildSessionCredentials credential)
    {
        string name = credential.UserName;
        string domain = credential.Domain;
        if (domain == ".") domain = Environment.MachineName;
        if (string.Equals(name, account.Name, StringComparison.OrdinalIgnoreCase) &&
            (domain == "" || string.Equals(account.Domain, domain, StringComparison.OrdinalIgnoreCase))) return true;
        if (account != Desktop) return false;
        try
        {
            var identity = new NTAccount(domain == "" ? name : $@"{domain}\{name}");
            return identity.Translate(typeof(SecurityIdentifier)).Value == account.Sid;
        }
        catch (SystemException) { return false; }
    }

    /// <summary>从系统读取 Unicode 会话字段；查询失败不能作为账户为空的证据。</summary>
    private static string? ReadWts(SessionId session, int field)
    {
        if (!WTSQuerySessionInformationW(0, session.Value, field, out nint data, out uint size)) return null;
        try { return size > 2 ? Marshal.PtrToStringUni(data) : null; }
        finally { WTSFreeMemory(data); }
    }

    /// <summary>按内置 SID 查找本地化的组名。</summary>
    private static string Group(WellKnownSidType type) =>
        new SecurityIdentifier(type, null).Translate(typeof(NTAccount)).Value.Split('\\').Last();

    /// <summary>只检查名称是否被占用，不读取或修改已有账户的凭据。</summary>
    public bool Exists(string name) => ReadUser(name) != null;

    /// <summary>每次授权前重新取得实际 SID、名称和禁用标志。</summary>
    private static (LoginAccount Identity, string? Comment, uint Flags)? ReadUser(string name)
    {
        int error = NetUserGetInfo(0, name, 23, out nint data);
        if (error == 2221) return null;
        if (error != 0) throw Failure(error);
        try
        {
            var info = Marshal.PtrToStructure<UserInfo23>(data);
            return (new(Marshal.PtrToStringUni(info.Name)!, new SecurityIdentifier(info.Sid).Value, Environment.MachineName),
                Marshal.PtrToStringUni(info.Comment), info.Flags);
        }
        finally { NetApiBufferFree(data); }
    }

    /// <summary>阻止对已删除、禁用、改名、同名重建或未登记的账户授予权限。</summary>
    private void Validate(LoginAccount account)
    {
        if (!Registered.Contains(account) || account.Sid == Desktop.Sid || ReadUser(account.Name) is not { } live ||
            live.Identity != account || (live.Flags & 2) != 0) throw new InvalidOperationException(UiText.LocalChanged);
    }

    /// <summary>根据实际本地组（包括间接成员）显示类型，不缓存创建时的选择。</summary>
    public bool IsAdministrator(LoginAccount account)
    {
        Validate(account);
        return InGroup(account, Admins.Value, includeIndirect: true);
    }

    /// <summary>查询本机组。判断已有权限时包括间接成员，撤销前则必须确认是直接成员。</summary>
    private static bool InGroup(LoginAccount account, string group, bool includeIndirect)
    {
        int error = NetUserGetLocalGroups(0, account.Name, 0, includeIndirect ? 1 : 0, out nint data, -1, out int count, out _);
        try
        {
            if (error != 0) throw Failure(error);
            for (int i = 0; i < count; i++)
                if (string.Equals(Marshal.PtrToStringUni(Marshal.ReadIntPtr(data, i * IntPtr.Size)), group,
                    StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        finally { if (data != 0) NetApiBufferFree(data); }
    }

    /// <summary>创建、改类型和删除共用主桌面账户的互斥锁，持锁后再读登记。</summary>
    private T WithRegistration<T>(Func<IReadOnlyList<LoginAccount>, T> update)
    {
        if (!StartupElevation.IsAdministrator()) throw new InvalidOperationException(UiText.LocalAdminRequired);
        using var gate = new Mutex(false, @"Global\Sidetto.CreateAccount." + Desktop.Sid);
        try { if (!gate.WaitOne(0)) throw new InvalidOperationException(UiText.CredentialsBusy); }
        catch (AbandonedMutexException) { }
        try { return update(Registered); }
        finally { gate.ReleaseMutex(); }
    }

    /// <summary>新建或改类型前按实际组成员重新检查名额。</summary>
    private LoginAccount UpdateRegistration(bool admin, LoginAccount? editing, Func<IReadOnlyList<LoginAccount>, LoginAccount> update) =>
        WithRegistration(accounts =>
        {
            var profiles = accounts.Select(a => new LocalProfile(a, IsAdministrator(a))).ToArray();
            if (editing != null && !profiles.Contains(new LocalProfile(editing, !admin)))
                throw new InvalidOperationException(UiText.LocalChanged);
            if (!LocalProfile.Available(profiles, admin, editing)) throw new InvalidOperationException(UiText.RoleOccupied);
            return update(accounts);
        });

    /// <summary>按用户确认的类型创建本机账户，以一次性标记核实新 SID 后再登记和分组。</summary>
    public LoginAccount Create(string name, bool admin, WindowsChildSessionCredentials credential) =>
        UpdateRegistration(admin, null, accounts =>
        {
            if (Exists(name)) throw new InvalidOperationException(UiText.LocalNameTaken);
            using var key = Registry.LocalMachine.CreateSubKey(Registration);
            string marker = $"Sidetto {Guid.NewGuid():N}";
            using var password = credential.CopyPassword();
            nint secret = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                var user = new UserInfo1 { Name = name, Password = secret, Privilege = 1, Comment = marker, Flags = 0x201 };
                int error = NetUserAdd(0, 1, ref user, out _);
                if (error != 0) throw Failure(error);
            }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(secret); }
            try
            {
                var created = ReadUser(name);
                if (created == null || created.Value.Comment != marker || created.Value.Identity.Name != name)
                    throw new InvalidOperationException();
                var account = created.Value.Identity;
                key.SetValue(Desktop.Sid, accounts.Append(account).SelectMany(a => new[] { a.Sid, a.Name }).ToArray(),
                    RegistryValueKind.MultiString);
                UpdateGroup(account, Users.Value, true);
                if (admin) UpdateGroup(account, Admins.Value, true);
                return account;
            }
            catch (Exception ex) when (ex is SystemException or InvalidDataException)
            { throw new InvalidOperationException(string.Format(UiText.LocalPartial, name)); }
        });

    /// <summary>仅调整已登记的独立账户在管理员组中的直接成员身份。</summary>
    public void SetAdministrator(LoginAccount account, bool enabled) => UpdateRegistration(enabled, account, _ =>
    {
        UpdateGroup(account, Admins.Value, enabled);
        return account;
    });

    /// <summary>卸载前检查所有待删账户的占用和创建标记，不改变用户已选择的登录账户。</summary>
    internal void CheckRemovable(LoginAccount account, bool administrator) => WithRegistration(accounts =>
    {
        RequireRemovable(accounts, account, administrator, selected: false);
        return true;
    });

    /// <summary>每一次真正删除前都重复检查；预检通过并不能证明稍后仍无人使用。</summary>
    private void RequireRemovable(IReadOnlyList<LoginAccount> accounts, LoginAccount account, bool administrator, bool selected)
    {
        if (!accounts.Contains(account) || (selected && SelectedSid != account.Sid) || account.Sid == Desktop.Sid ||
            account.Domain != Environment.MachineName || IsAdministrator(account) != administrator)
            throw new InvalidOperationException(UiText.LocalChanged);
        var inspector = new WindowsSessionInspector();
        var parent = inspector.GetCurrentSession();
        if (!parent.IsDesktopReady || !Matches(Desktop, parent.Id)) throw new InvalidOperationException(UiText.OwnerMismatch);
        if (inspector.TryGetChildSession() != null)
            throw new InvalidOperationException(UiText.SessionBlocked);
        var stations = ParentRecoverySessions.ReadSessions();
        RequireUnused(account, stations.Select(s => s.User), Registry.Users.GetSubKeyNames());
        if (!stations.Any(s => s.Id == parent.Id.Value && s.State == 0 && s.BelongsTo(Desktop.Qualified)) ||
            !accounts.SequenceEqual(Registered) || (selected && SelectedSid != account.Sid))
            throw new InvalidOperationException(UiText.OwnerMismatch);

        // 登记里的域固定为本机名，还要让 Windows 通过 SID 确认实际所属域。
        var sid = new SecurityIdentifier(account.Sid);
        try
        {
            if (!string.Equals(sid.Translate(typeof(NTAccount)).Value, account.Qualified, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.LocalChanged);
        }
        catch (IdentityNotMappedException) { throw new InvalidOperationException(UiText.LocalChanged); }

        // Windows 的删除接口接受名称，最后一步重新核对 SID 和本应用创建时写入的标记。
        CreationMarker(account);
    }

    /// <summary>删除及远程登录授权均需核对创建时写入的随机标记，拒绝已禁用或同名重建的账户。</summary>
    private static string CreationMarker(LoginAccount account)
    {
        if (ReadUser(account.Name) is not { } live || live.Identity != account || (live.Flags & 2) != 0 ||
            !HasCreationMarker(live.Comment)) throw new InvalidOperationException(UiText.LocalChanged);
        return live.Comment!;
    }

    /// <summary>核对本机登记、创建标记及所有桌面的使用情况。只删除本机用户，不删除用户配置文件。</summary>
    public bool Delete(LoginAccount account, bool administrator) => WithRegistration(accounts =>
    {
        using var key = Registry.LocalMachine.OpenSubKey(Registration, writable: true)
            ?? throw new InvalidOperationException(UiText.LocalChanged);
        RequireRemovable(accounts, account, administrator, selected: true);
        int error = NetUserDel(0, account.Name);
        if (error != 0) throw new InvalidOperationException(string.Format(UiText.LocalDeleteFailed, error));
        try
        {
            ForgetRegistration(key, accounts, account);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { return false; }
    });

    /// <summary>账户删除成功但登记写回失败时，只补写原 SID 的登记，不重复调用 Windows 删除接口。</summary>
    internal void RetryRegistration(LoginAccount account) => WithRegistration(accounts =>
    {
        if (accounts.Contains(account))
        {
            if (ReadUser(account.Name) is { } live && live.Identity.Sid == account.Sid)
                throw new InvalidOperationException(UiText.LocalChanged);
            using var key = Registry.LocalMachine.OpenSubKey(Registration, writable: true)
                ?? throw new InvalidOperationException(UiText.LocalChanged);
            ForgetRegistration(key, accounts, account);
        }
        return true;
    });

    /// <summary>保留其他独立账户的登记。</summary>
    private void ForgetRegistration(RegistryKey key, IReadOnlyList<LoginAccount> accounts, LoginAccount account)
    {
        key.DeleteValue(RemoteLogonKey(account), throwOnMissingValue: false);
        var remaining = accounts.Where(a => a != account).SelectMany(a => new[] { a.Sid, a.Name }).ToArray();
        if (remaining.Length == 0) key.DeleteValue(Desktop.Sid, throwOnMissingValue: false);
        else key.SetValue(Desktop.Sid, remaining, RegistryValueKind.MultiString);
    }

    /// <summary>包括锁定、断开的桌面和仍被后台进程加载的用户配置；同名且域不明时也先停止。</summary>
    internal static void RequireUnused(LoginAccount account, IEnumerable<string?> users, IEnumerable<string> loadedProfiles)
    {
        if (users.Contains(account.Name, StringComparer.OrdinalIgnoreCase) || loadedProfiles.Any(sid =>
            string.Equals(sid, account.Sid, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sid, account.Sid + "_Classes", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(UiText.LocalInUse);
    }

    /// <summary>只接受创建流程生成的完整标记，不能仅凭名称或前缀删除用户。</summary>
    internal static bool HasCreationMarker(string? comment) => comment is { Length: 40 } &&
        comment.StartsWith("Sidetto ", StringComparison.Ordinal) && Guid.TryParseExact(comment.AsSpan(8), "N", out _);

    /// <summary>用 SID 变更单个成员。返回 false 表示原本就是成员，不能把这次请求记作新增授权。</summary>
    private bool UpdateGroup(LoginAccount account, string group, bool add)
    {
        if (!StartupElevation.IsAdministrator()) throw new InvalidOperationException(UiText.LocalAdminRequired);
        Validate(account);
        var sid = new SecurityIdentifier(account.Sid);
        byte[] bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            nint member = handle.AddrOfPinnedObject();
            int result = add ? NetLocalGroupAddMembers(0, group, 0, ref member, 1)
                : NetLocalGroupDelMembers(0, group, 0, ref member, 1);
            if (add && result == 1378) return false;
            if (result != 0) throw Failure(result);
            return true;
        }
        finally { handle.Free(); }
    }

    /// <summary>只显示错误码和可操作提示，避免在日志中包含系统调用的参数。</summary>
    private static InvalidOperationException Failure(int error) => new(error switch
    {
        5 => UiText.LocalAdminRequired,
        1379 or 2223 or 2224 => UiText.LocalNameTaken,
        2202 => UiText.InvalidLocalName,
        2245 or 1325 => UiText.LocalPasswordPolicy,
        _ => string.Format(UiText.LocalWinError, error)
    });

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo1
    {
        public string Name;
        public nint Password;
        public uint Age, Privilege;
        public nint Home;
        public string Comment;
        public uint Flags;
        public nint Script;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo23
    {
        public nint Name, FullName, Comment;
        public uint Flags;
        public nint Sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetUserAdd(nint server, int level, ref UserInfo1 info, out uint parameter);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetUserDel(nint server, string name);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetUserGetInfo(nint server, string name, int level, out nint buffer);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetUserGetLocalGroups(nint server, string user, int level, int flags, out nint data,
        int size, out int count, out int total);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetLocalGroupAddMembers(nint server, string group, int level, ref nint sid, int count);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NetLocalGroupDelMembers(nint server, string group, int level, ref nint sid, int count);
    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint data);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformationW(nint server, uint session, int field, out nint data, out uint size);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(nint data);
}
