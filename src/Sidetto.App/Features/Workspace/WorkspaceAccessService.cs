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

    internal async Task<WorkspaceAccessReport> CheckAsync(string target, CancellationToken cancellationToken = default)
    {
        var snapshot = _snapshot();
        return await Task.Run(() => CheckCore(target, snapshot, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只为弹窗列出的目录和账户补齐缺少的权限；确认后身份或授权范围变化时重新询问。</summary>
    internal async Task<WorkspaceGrantResult> GrantAsync(WorkspaceAccessReport consent, CancellationToken cancellationToken = default)
    {
        string target = consent.TargetPath;
        if (!_platform.IsAdministrator)
            return new(false, UiText.LocalAdminRequired);
        var snapshot = _snapshot();
        return await Task.Run(() =>
        {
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
                if (Path.GetPathRoot(WorkspacePaths.Normalize(target)) == WorkspacePaths.Normalize(target) ||
                    WorkspacePaths.IsWithinMetadata(target, WorkspacePaths.DefaultRoot(_platform.GetPublicFolder())))
                    return new WorkspaceGrantResult(false, UiText.WorkspacePathUnsupported);
                for (var folder = new DirectoryInfo(target); folder != null; folder = folder.Parent)
                    if (_platform.IsReparsePoint(folder.FullName))
                        return new WorkspaceGrantResult(false, UiText.WorkspaceReparsePoint);
                _security.GrantModify(target, live.Missing
                    .Select(item => item.Account.Account.Sid)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                var report = CheckCore(target, snapshot, cancellationToken);
                return report.AllAllowed
                    ? new WorkspaceGrantResult(true, null, report)
                    : new WorkspaceGrantResult(false, ReportMissing(report), report);
            }
            catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
            {
                _log(string.Format(UiText.WorkspaceGrantFailed, target, ex.Message), LogLevel.Error);
                return new WorkspaceGrantResult(false, string.Format(UiText.WorkspaceGrantFailed, target, ex.Message));
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<WorkspaceGrantResult> RecheckAsync(string target, CancellationToken cancellationToken = default)
    {
        var report = await CheckAsync(target, cancellationToken).ConfigureAwait(false);
        return report.AllAllowed
            ? new WorkspaceGrantResult(true, null, report)
            : new WorkspaceGrantResult(false, ReportMissing(report), report);
    }

    internal async Task RemoveAccountAsync(string? currentWorkspace, string publicRoot, string sid,
        CancellationToken cancellationToken = default)
    {
        if (!_platform.IsAdministrator || string.IsNullOrWhiteSpace(sid)) return;
        await Task.Run(() =>
        {
            foreach (string directory in new[] { currentWorkspace, publicRoot }
                         .Where(path => !string.IsNullOrWhiteSpace(path) && _platform.DirectoryExists(path!))
                         .Select(path => WorkspacePaths.Normalize(path!))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!_platform.IsReparsePoint(directory) && !WorkspacePaths.IsWithinMetadata(directory, publicRoot))
                        _security.RemoveExplicitSid(directory, sid);
                }
                catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
                { _log(string.Format(UiText.WorkspaceAclCleanupFailed, directory, ex.Message), LogLevel.Warning); }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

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
