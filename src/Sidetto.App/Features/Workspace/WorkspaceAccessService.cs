// 文件职责：汇总主桌面和独立账户，调用平台安全接口输出逐账户权限结果并执行授权同步。
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed record WorkspaceAccount(LoginAccount Account, bool? Administrator, bool IsDesktop = false)
{
    internal string Role => Administrator == true ? UiText.Administrator
        : Administrator == false ? UiText.StandardRole : UiText.CannotConfirm;
}

internal sealed record WorkspaceAccountCheck(WorkspaceAccount Account, bool CanModify, string? Reason);

internal sealed record WorkspaceAccessReport(
    string TargetPath,
    IReadOnlyList<WorkspaceAccountCheck> Accounts,
    string? Error)
{
    internal bool AllAllowed => Error == null && Accounts.All(account => account.CanModify);
    internal IReadOnlyList<WorkspaceAccountCheck> Missing => Accounts.Where(account => !account.CanModify).ToArray();
}

internal sealed record WorkspaceGrantResult(bool Succeeded, string? Error, WorkspaceAccessReport? Report = null);

internal sealed record WorkspaceAccountSnapshot(IReadOnlyList<WorkspaceAccount> Accounts, string? Error)
{
    internal static WorkspaceAccountSnapshot Capture(SessionAccounts accounts)
    {
        if (accounts.Problem != null) return new([], accounts.Problem);
        if (accounts.Profiles.Any(profile => !profile.Administrator.HasValue)) return new([], UiText.LocalChanged);
        var list = new List<WorkspaceAccount> { new(accounts.Desktop, true, true) };
        list.AddRange(accounts.Profiles.Select(profile => new WorkspaceAccount(profile.Account, profile.Administrator)));
        return new(list, null);
    }
}

internal sealed class WorkspaceAccessService
{
    private readonly IWorkspacePlatform _platform;
    private readonly IWorkspaceSecurityPlatform _security;
    private readonly Func<WorkspaceAccountSnapshot> _snapshot;
    private readonly Action<string, LogLevel> _log;

    internal WorkspaceAccessService(IWorkspacePlatform platform, IWorkspaceSecurityPlatform security,
        Func<WorkspaceAccountSnapshot> snapshot, Action<string, LogLevel> log)
    {
        _platform = platform;
        _security = security;
        _snapshot = snapshot;
        _log = log;
    }

    /// <summary>在同一个工作线程读取账户归属和目录权限，避免等待 Windows 查询时阻塞主窗口。</summary>
    internal Task<WorkspaceAccessReport> CheckAsync(string target, CancellationToken cancellationToken = default) =>
        Task.Run(() => CheckCore(target, _snapshot(), cancellationToken), cancellationToken);

    /// <summary>只为弹窗列出的目录和账户补齐缺少的权限；确认后身份或授权范围变化时重新询问。</summary>
    internal Task<WorkspaceGrantResult> GrantAsync(WorkspaceAccessReport consent, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            string target = consent.TargetPath;
            if (!_platform.IsAdministrator)
                return new WorkspaceGrantResult(false, UiText.LocalAdminRequired);
            var snapshot = _snapshot();
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Error != null) return new WorkspaceGrantResult(false, snapshot.Error);
            if (consent.Error != null || !snapshot.Accounts.SequenceEqual(consent.Accounts.Select(check => check.Account)))
                return new WorkspaceGrantResult(false, consent.Error ?? UiText.LocalChanged);
            var live = CheckCore(target, snapshot, cancellationToken);
            if (live.Error != null) return new WorkspaceGrantResult(false, live.Error, live);
            if (live.AllAllowed) return new WorkspaceGrantResult(true, null, live);
            var approved = consent.Missing.Select(item => item.Account).ToHashSet();
            if (live.Missing.Any(item => !approved.Contains(item.Account)))
                return new WorkspaceGrantResult(false, ReportMissing(live), live);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // 逐户检查目录可能耗时。提交前再核对身份及角色，不能沿用已变更的账户名单。
                var latest = _snapshot();
                cancellationToken.ThrowIfCancellationRequested();
                if (latest.Error != null || !latest.Accounts.SequenceEqual(snapshot.Accounts))
                    return new WorkspaceGrantResult(false, latest.Error ?? UiText.LocalChanged);
                if (Path.GetPathRoot(WorkspacePaths.Normalize(target)) == WorkspacePaths.Normalize(target) ||
                    WorkspacePaths.IsWithinMetadata(target, WorkspacePaths.DefaultRoot(_platform.GetPublicFolder())))
                    return new WorkspaceGrantResult(false, UiText.WorkspacePathUnsupported);
                for (var folder = new DirectoryInfo(target); folder != null; folder = folder.Parent)
                    if (_platform.IsReparsePoint(folder.FullName))
                        return new WorkspaceGrantResult(false, UiText.WorkspaceReparsePoint);
                cancellationToken.ThrowIfCancellationRequested();
                _security.GrantModify(target, live.Missing
                    .Select(item => item.Account.Account.Sid)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                var report = CheckCore(target, latest, cancellationToken);
                return report.AllAllowed
                    ? new WorkspaceGrantResult(true, null, report)
                    : new WorkspaceGrantResult(false, ReportMissing(report), report);
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            {
                _log(string.Format(UiText.WorkspaceGrantFailed, target, ex.Message), LogLevel.Error);
                return new WorkspaceGrantResult(false, string.Format(UiText.WorkspaceGrantFailed, target, ex.Message));
            }
        }, cancellationToken);

    internal async Task<WorkspaceGrantResult> RecheckAsync(string target, CancellationToken cancellationToken = default)
    {
        var report = await CheckAsync(target, cancellationToken).ConfigureAwait(false);
        return report.AllAllowed
            ? new WorkspaceGrantResult(true, null, report)
            : new WorkspaceGrantResult(false, ReportMissing(report), report);
    }

    /// <summary>只撤销已删除 SID 的显式规则。离线与访问失败返回调用方，不把漏清误报成已完成。</summary>
    internal void RemoveAccountAccess(string directory, string publicRoot, string sid)
    {
        if (!_platform.IsAdministrator) throw new InvalidOperationException(UiText.LocalAdminRequired);
        if (string.IsNullOrWhiteSpace(sid) || sid == _platform.GetCurrentUserSid())
            throw new InvalidOperationException(UiText.OwnerMismatch);
        if (ValidateTarget(directory) is string error) throw new InvalidOperationException(error);
        string target = WorkspacePaths.Normalize(directory);
        if (Path.GetPathRoot(target) == target || WorkspacePaths.IsWithinMetadata(target, publicRoot) ||
            (WorkspacePaths.ContainsFixedPublicRoot(target, publicRoot) && !WorkspacePaths.EqualsPath(target, publicRoot)))
            throw new InvalidOperationException(UiText.WorkspacePathUnsupported);
        for (var folder = new DirectoryInfo(target); folder != null; folder = folder.Parent)
            if (_platform.IsReparsePoint(folder.FullName)) throw new InvalidOperationException(UiText.WorkspaceReparsePoint);
        _security.RemoveExplicitSid(target, sid);
        if (!_platform.DirectoryExists(target)) throw new InvalidOperationException(UiText.WorkspaceMissing);
    }

    /// <summary>单个目录不可用时继续处理另一个目录，然后把待处理项交回上层。</summary>
    internal Task RemoveAccountAsync(string? currentWorkspace, string publicRoot, string sid,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        List<string> errors = [];
        foreach (string directory in new[] { currentWorkspace, publicRoot }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { RemoveAccountAccess(directory, publicRoot, sid); }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            { errors.Add(string.Format(UiText.WorkspaceAclCleanupFailed, directory, ex.Message)); }
        }
        if (errors.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }, cancellationToken);

    private WorkspaceAccessReport CheckCore(string target, WorkspaceAccountSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.Error != null) return new(target, [], snapshot.Error);
        cancellationToken.ThrowIfCancellationRequested();
        string? error = ValidateTarget(target);
        if (error != null) return new(target, [], error);
        var checks = new List<WorkspaceAccountCheck>();
        foreach (var account in snapshot.Accounts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WorkspaceSecurityCheck result;
            try
            {
                result = _security.Check(target, account.IsDesktop ? null : account.Account.Sid, account.Account.Qualified);
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            {
                result = new(false, string.Format(UiText.WorkspaceAccessUnknown, account.Account.Qualified, ex.Message));
            }
            checks.Add(new WorkspaceAccountCheck(account, result.Allowed, result.Reason));
        }
        return new(target, checks, null);
    }

    private string? ValidateTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || !WorkspacePaths.IsSupportedLocalPath(target))
            return UiText.WorkspacePathUnsupported;
        string normalized;
        try { normalized = WorkspacePaths.Normalize(target); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return UiText.WorkspacePathUnsupported; }
        if (!_platform.IsDriveReady(normalized)) return UiText.WorkspaceDriveOffline;
        if (!_platform.DirectoryExists(normalized)) return UiText.WorkspaceMissing;
        if (_platform.IsReparsePoint(normalized)) return UiText.WorkspaceReparsePoint;
        return null;
    }

    internal static string ReportMissing(WorkspaceAccessReport report)
    {
        if (report.Error != null) return report.Error;
        var missing = report.Missing;
        if (missing.Count == 0) return "";
        return string.Format(UiText.WorkspacePermissionMissing, report.TargetPath,
            string.Join(", ", missing.Select(item => $"{item.Account.Account.Qualified} ({item.Account.Role})")));
    }
}
