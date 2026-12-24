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

    internal async Task<WorkspaceGrantResult> GrantAsync(string target, CancellationToken cancellationToken = default)
    {
        if (!_platform.IsAdministrator)
            return new(false, UiText.LocalAdminRequired);
        var snapshot = _snapshot();
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Error != null) return new WorkspaceGrantResult(false, snapshot.Error);
            string? targetError = ValidateTarget(target);
            if (targetError != null) return new WorkspaceGrantResult(false, targetError);
            try
            {
                _security.GrantModify(target, snapshot.Accounts
                    .Select(account => account.Account.Sid)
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

    internal Task<WorkspaceGrantResult> SyncAfterAccountCreatedAsync(string? currentWorkspace, string publicRoot,
        LoginAccount account, CancellationToken cancellationToken = default) =>
        SyncAccountsCoreAsync(currentWorkspace, publicRoot, account.Sid, cancellationToken);

    internal Task<WorkspaceGrantResult> SyncAllAsync(string? currentWorkspace, string publicRoot,
        CancellationToken cancellationToken = default) =>
        SyncAccountsCoreAsync(currentWorkspace, publicRoot, null, cancellationToken);

    private async Task<WorkspaceGrantResult> SyncAccountsCoreAsync(string? currentWorkspace, string publicRoot,
        string? extraSid, CancellationToken cancellationToken)
    {
        if (!_platform.IsAdministrator)
            return new(false, UiText.LocalAdminRequired);
        var snapshot = _snapshot();
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Error != null) return new WorkspaceGrantResult(false, snapshot.Error);
            string[] sids = snapshot.Accounts
                .Select(item => item.Account.Sid)
                .Concat(extraSid == null ? [] : new[] { extraSid })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var targets = new[] { currentWorkspace, publicRoot }
                .Where(path => !string.IsNullOrWhiteSpace(path) && _platform.DirectoryExists(path!) && !_platform.IsReparsePoint(path!))
                .Select(path => WorkspacePaths.Normalize(path!))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            List<string> errors = [];
            foreach (string target in targets)
            {
                try
                {
                    if (WorkspacePaths.IsSameOrInside(WorkspacePaths.MetadataDirectory(publicRoot), target)) continue;
                    _security.GrantModify(target, sids);
                }
                catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex))
                {
                    string message = string.Format(UiText.WorkspaceGrantFailed, target, ex.Message);
                    errors.Add(message);
                    _log(message, LogLevel.Warning);
                }
            }
            var currentTarget = string.IsNullOrWhiteSpace(currentWorkspace) ? publicRoot : currentWorkspace!;
            var report = ValidateTarget(currentTarget) == null
                ? CheckCore(currentTarget, snapshot, cancellationToken)
                : new WorkspaceAccessReport(currentTarget, [], ValidateTarget(currentTarget));
            if (errors.Count == 0 && report.AllAllowed) return new WorkspaceGrantResult(true, null, report);
            string error = errors.Count > 0 ? string.Join("\n", errors) : ReportMissing(report);
            return new WorkspaceGrantResult(false, error, report);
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
                try { _security.RemoveExplicitSid(directory, sid); }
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
