# 文件职责：在已编译的 Release 输出上跑 Beta 2 离屏回归。只收录已核对的模拟、临时目录或临时配置测试。
# 新增测试后，先检查所属类是否会显示窗口、接管输入、访问实际凭据、操作账户、会话或安装，再更新列表。
[CmdletBinding()]
param(
    [ValidateSet('zh-CN','en-US')][string[]]$Language = @('zh-CN','en-US'),
    [ValidateSet('App','Core')][string[]]$Suite = @('App','Core')
)
$ErrorActionPreference = 'Stop'
$cases = @{
    App = @(
        'TestDisplayLanguage.', 'AccountAccessTests.', 'AccountCredentialFlowTests.', 'AccountHomeTests.', 'RemoteRdpConnectionTests.',
        'AccountLayoutTests.', 'AccountPreferencesBindingTests.', 'AccountPreviewPreferencesTests.',
        'ActivityLogTests.', 'ArchitectureTests.', 'AssistantPreferencesTests.', 'AssistantHandoffTests.', 'ChildConnectionFailureTests.',
        'SettingsComboBoxTests.ClosedSelectorScrollsPageWithoutChangingSelection',
        'ChildSessionProofTests.', 'CredentialConnectionGuideTests.', 'CredentialSaveCheckTests.', 'DesktopInstanceTests.',
        'DisplayLanguageTests.', 'DesktopResolutionCheckTests.', 'IndependentAccountUninstallerTests.', 'IndependentStartupRestoreTests.', 'IndependentTaskRestoreTests.',
        'InstallationDirectoryTests.', 'InstallationRepairTests.', 'ParentDisconnectWatchTests.', 'PreviewCloseTests.',
        'PreviewInputLifecycleTests.', 'PreviewMouseCaptureTests.', 'PreviewPreferencesTests.', 'ReleaseUpdateFeedTests.',
        'RemoteAppIconTests.', 'RemoteAppInstallationsTests.', 'RemoteControlTests.', 'SessionAccountsTests.',
        'RemoteLogonTests.', 'UnlockFailureTests.', 'WindowsFeedbackTests.',
        'SessionConnectionTests.', 'SettingsPlacementTests.', 'SettingsHotkeyTests.ChordsPreserveTypingAndReservedKeys',
        'ShortcutBannerTests.', 'SignedProjectFeedTests.', 'StartupElevationTests.', 'StartupInventoryTests.',
        'StartupRuleTests.RestoresOriginalShortcutBytes', 'StartupRuleTests.ScriptShortcutRespectsStartupFolderBoundaries',
        'StartupRuleTests.ReportsTaskPolicyIndependentlyOfProtection', 'StartupRuleTests.OfflineTriggerRepairRequiresUnmappedIdentityAndMatchingConsent',
        'StartupRuleTests.LegacyBackup', 'StartupRuleTests.AfterRegistrationSwitchOnlyVerifiedDuplicateMayBeRemoved',
        'StartupRuleTests.UninstallCanRetryAfterOneMissingBackup',
        'StartupRuleTests.BulkActionsRespectWindowsAndContinueAfterStaleEntry', 'StartupRuleTests.RejectsProtectedDisabledAndStaleEntries',
        'UpdateDisconnectTests.', 'UpdateDownloadTests.', 'UpdateFileUseTests.', 'UpdatePreferencesTests.',
        'UserDataMigrationTests.', 'WindowSizeMemoryTests.FitRespectsMonitorDpiAndWorkingArea',
        'WindowSizeMemoryTests.MinimumPreviewFitsScreen', 'WorkspaceCleanupTests.', 'WorkspaceConfigTests.', 'WorkspaceLayoutTests.',
        'WorkspaceTransferTests.', 'WorkspaceAccessTests.ReportListsSpecificMissingAccounts',
        'WorkspaceAccessTests.GrantIsRejectedWhenNotElevatedAndSucceedsThenRechecks',
        'WorkspaceAccessTests.GrantFailureReturnsErrorAndMissingReportStaysVisible',
        'WorkspaceAccessTests.RecheckDoesNotGrantAndAccountRemovalCleansBoth',
        'WorkspaceAccessTests.SnapshotProblemBlocksCheckAndGrant',
        'WorkspaceAccessTests.ChangedAccountOrExpandedScopeRequiresNewConsent',
        'WorkspaceAccessTests.BlockedSnapshotDoesNotBlockCallerOrGrantToChangedAccounts',
        'StartupRuleTests.ChecksEffectiveTaskWritePermission'
    )
    Core = @(
        'TestDisplayLanguage.', 'SessionIdTests.', 'PreviewViewportTests.', 'ChildSessionPreviewSettingsTests.',
        'ChildProcessStartRequestTests.', 'SessionAgentProtocolTests.', 'WindowsChildSessionCredentialVerifierTests.',
        'ParentSessionRecoveryTests.', 'WindowsChildSessionProcessLauncherTests.', 'ProcessTransportTests.SessionPipe_',
        'WindowsSessionInspectorTests.ChildInfoEx_', 'WindowsSessionInspectorTests.UnhandledQueryError_',
        'ChildSessionPreviewPanelTests.Constructor_', 'ChildSessionPreviewPanelTests.SetPreviewState_',
        # 控件用例只在离屏状态配置属性或注入模拟通知。唯一调用 ConnectPreview 的用例由假观察器在创建控件前拒绝。
        'ChildSessionPreviewControlTests.', 'RemoteRdpTests.'
    )
}
$failed = @()
foreach ($name in $Suite) {
    $project = Join-Path $PSScriptRoot "Sidetto.$name.Tests/Sidetto.$name.Tests.csproj"
    $filter = ($cases[$name] | ForEach-Object { "FullyQualifiedName~.$_" }) -join '|'
    # 真实窗口即使不激活且完全在屏幕之外，也留给单独的窗口回归和 CI。
    if ($name -eq 'App') { $filter = "($filter)&TestCategory!=OffscreenWindow" }
    foreach ($locale in $Language) {
        Write-Host "Sidetto.$name.Tests / $locale"
        dotnet test --project $project -c Release --no-build --filter $filter -e "SIDETTO_TEST_LANGUAGE=$locale" `
            -e SIDETTO_TEST_TRANSPORT=0 -e SIDETTO_HOME_CAPTURE= -e SIDETTO_LAYOUT_OUTPUT=
        if ($LASTEXITCODE -ne 0) { $failed += "$name/$locale" }
    }
}
if ($failed.Count) { throw "未通过：$($failed -join '、')" }
