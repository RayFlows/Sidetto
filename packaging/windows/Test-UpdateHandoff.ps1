<#
.SYNOPSIS
    以随机安装标识跑通「下载已验证 → 更新器就绪 → 取消或授权 → 覆盖安装 → 启动新版」。
.DESCRIPTION
    使用无 RDP 能力的最小测试宿主和生产更新器、交接代码、Inno 配方。所有文件和卸载记录隔离，
    保留其他应用和本机原有安装。仅在确认本轮标识后卸载。
.PARAMETER ElevatedHost
    用 Windows 的管理员授权启动一次隔离宿主，验证从已授权窗口直接交接至当前用户安装器。
.PARAMETER RequestAdministratorOnRestart
    在本轮专属注册表项开启启动授权，要求更新后实际执行窗口逻辑的进程具有管理员权限。
.PARAMETER VerifyRestartConsent
    交互验收 Windows 授权结果。点「是」须取得管理员权限，点「否」须记录用户取消并打开普通窗口。
.PARAMETER RenameToSidetto
    模拟从过渡版的 SideStage.exe 升级并重启到 Sidetto.exe。
.PARAMETER BridgeUpdater
    指定从 v0.3.0 正式版解出的 SideStage.Updater.exe，搭配该版的隔离宿主和交接代码验收更名升级。
.PARAMETER NextLanguage
    在当前窗口选择下次启动的语言。安装进度沿用当前语言，更新后检查新的选择。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Iscc, [switch] $ElevatedHost, [switch] $RequestAdministratorOnRestart,
    [switch] $VerifyRestartConsent, [switch] $RenameToSidetto, [string] $BridgeUpdater,
    [ValidateSet('zh-CN','en-US')][string] $Language = 'zh-CN',
    [ValidateSet('zh-CN','en-US')][string] $NextLanguage = $Language)
$ErrorActionPreference = 'Stop'
if ($BridgeUpdater -and $Language -ne $NextLanguage) { throw '过渡版宿主没有语言选项。' }
$root = (Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
$id = [guid]::NewGuid().ToString()
$run = Join-Path $root "artifacts/checks/handoff/$id"
$payload = Join-Path $run 'payload'
$dir = Join-Path $run 'installed'
$previousPrefix = if ($RenameToSidetto -or $BridgeUpdater) { 'SideStage' } else { 'Sidetto' }
$previousVersion = if ($BridgeUpdater) { '0.3.0' } else { '1.0.0' }
$nextVersion = if ($BridgeUpdater) { '0.3.1' } else { '1.1.0' }
$product = 'Sidetto'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$id}_is1"
$preferenceKey = "HKCU:\Software\Sidetto.Tests\$id"
$compiler = (Get-Command $Iscc -CommandType Application).Source
if ((Test-Path -LiteralPath $run) -or (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $preferenceKey)) { throw '隔离路径已占用。' }
$null = New-Item -ItemType Directory -Path $payload
if ($BridgeUpdater) {
    # 过渡版从自身目录复制 SideStage.Updater.exe。用该版的宿主复现真实文件名和交接流程。
    $bridgeSource = Join-Path $run 'bridge-source'
    $bridgePayload = Join-Path $run 'bridge'
    $commit = '45778e3d0734f57109fd3632086939d38a722147'
    & git -C $root archive --format=zip "--output=$run/bridge.zip" $commit -- Directory.Build.props global.json `
        tests/UpdaterFixture src/Sidetto.App/Features/Updates src/Sidetto.App/Features/Startup/StartupElevation.cs `
        src/Sidetto.App/Features/Startup/StartupUserAccess.cs
    if ($LASTEXITCODE) { throw '无法读取 v0.3.0 的交接代码，请确认本地有该版本的提交。' }
    Expand-Archive -LiteralPath "$run/bridge.zip" -DestinationPath $bridgeSource
    & dotnet publish "$bridgeSource/tests/UpdaterFixture" -c Release -r win-x64 --self-contained false `
        "-p:Version=$previousVersion" -o $bridgePayload
    if ($LASTEXITCODE) { throw '过渡版验收宿主编译失败。' }
    Copy-Item -LiteralPath $BridgeUpdater -Destination "$bridgePayload/SideStage.Updater.exe"
    # 固定 v0.3.0 已签名安装文件清单里的摘要，防止误用改了名字的其他版本。
    $bridgeHash = '7d8dd6bebfc12cd31029f25973e45614b11b59b688e1ff6e67672718f6376e7a'
    if ((Get-FileHash -LiteralPath "$bridgePayload/SideStage.Updater.exe").Hash -ne $bridgeHash) {
        throw '更新器与 v0.3.0 正式版的安装文件清单不符。'
    }
}
# 模拟更名时两份安装包共用一个宿主。旧入口的文件版本需要与首次安装记录相符，安装器才会清理它。
$fixtureVersion = if ($BridgeUpdater) { $nextVersion } else { $previousVersion }
& dotnet publish (Join-Path $root 'tests/UpdaterFixture') -c Release -r win-x64 --self-contained false "-p:Version=$fixtureVersion" -o $payload
if ($LASTEXITCODE) { throw '验收宿主编译失败。' }
$worker = Join-Path $run 'worker'
& dotnet publish (Join-Path $root 'src/Sidetto.Updater') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $worker
if ($LASTEXITCODE) { throw '更新器编译失败。' }
Copy-Item -LiteralPath "$worker/Sidetto.Updater.exe" -Destination $payload
$icon = Join-Path $root 'assets/branding/Sidetto.ico'
$recipe = Join-Path $run 'fixture.iss'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Sidetto.iss')).Replace('28C18EA6-CBC7-4C56-AFC2-A5307EAD9573', $id).
    Replace('{autoprograms}', '{app}\links\start').Replace('{autodesktop}', '{app}\links\desktop').
    Replace('{autopf}\{#ProductName}', $dir).Replace('..\..\assets\branding\Sidetto.ico', $icon)
$source = "#define IsolatedFixture`r`n" + $source
if (!$source.Contains("AppId={{$id}") -or $source -match '\{auto(desktop|programs)\}|28C18EA6') { throw '验收配方隔离失败。' }
# 仅在隔离安装包的真实文件进度回调中采样。只检查最终版本会漏掉「确实安装了，但窗口完全不可见」的回归。
$source += @'

[Code]
var
  ObservedProgress: Boolean;

{ 核对进度条及其父窗口的实际可见性，不把已创建但仍隐藏的向导当成安装反馈。 }
function IsWindowVisible(Wnd: HWND): Boolean;
  external 'IsWindowVisible@user32.dll stdcall';

{ 由安装器报告实质进度后，读回本轮窗口的标题和两种原生颜色；高对比度沿用用户配色。 }
procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var
  Gauge: HWND;
begin
  if ObservedProgress or (CurProgress <= 0) or (CurProgress >= MaxProgress) then exit;
  Gauge := WizardForm.ProgressGauge.Handle;
  if not IsWindowVisible(Gauge) or (WizardForm.PageNameLabel.Caption <> CustomMessage('InstallingUpdate')) then exit;
  if not HighContrastActive and ((SendMessage(Gauge, $040F, 0, 0) <> $003B5F7C) or
    (SendMessage(Gauge, $040E, 0, 0) <> $00C3DAE8)) then exit;
  ObservedProgress := True;
  Log('Sidetto fixture: visible install progress');
  Log('Sidetto fixture: language ' + ActiveLanguage);
end;
'@
[IO.File]::WriteAllText($recipe, $source, [Text.UTF8Encoding]::new($true))
foreach ($v in $previousVersion,$nextVersion) {
    $files = if ($BridgeUpdater -and $v -eq $previousVersion) { $bridgePayload } else { $payload }
    [IO.File]::WriteAllText("$files/fixture-only.txt", $v)
    $prefix = if ($v -eq $previousVersion) { $previousPrefix } else { $product }
    $renameHost = $prefix -eq 'SideStage' -and !$BridgeUpdater
    if ($renameHost) { Rename-Item -LiteralPath "$payload/Sidetto.exe" -NewName 'SideStage.exe' }
    & $compiler /Q "/DFilePrefix=$prefix" "/DAppVersion=$v" "/DFileVersion=$v.0" "/DPublishDir=$files" "/DOutputDirPath=$run" `
        "/DChineseMessages=$root/artifacts/tooling/ChineseSimplified-6.5.4.isl" "/DLegacyManifest=$PSScriptRoot/LegacyFlatFiles.sha256" $recipe
    if ($LASTEXITCODE) { throw '验收安装包编译失败。' }
    if ($renameHost) { Rename-Item -LiteralPath "$payload/SideStage.exe" -NewName 'Sidetto.exe' }
}
try {
    $null = New-Item -Path $preferenceKey -Force
    $ask = $RequestAdministratorOnRestart -or $VerifyRestartConsent
    $null = New-ItemProperty -LiteralPath $preferenceKey -Name 'RequestAdministratorOnStartup' -PropertyType DWord -Value ([int]$ask)
    $null = New-ItemProperty -LiteralPath $preferenceKey -Name 'DisplayLanguage' -Value $Language
    if ($NextLanguage -ne $Language) { [IO.File]::WriteAllText("$run/next-language.txt", $NextLanguage) }
    $first = Start-Process -FilePath "$run/$previousPrefix-$previousVersion-Setup-x64.exe" -ArgumentList "/VERYSILENT /NORESTART /SP- /DIR=`"$dir`"" -Wait -PassThru -WindowStyle Hidden
    if ($first.ExitCode -ne 0 -or (Get-ItemProperty -LiteralPath $key).InstallLocation.TrimEnd('\') -ne $dir) { throw '隔离安装未成功。' }
    $download = [IO.Directory]::CreateDirectory((Join-Path $run 'download')).FullName
    $next = "$download/$product-$nextVersion-Setup-x64.exe"
    & "$PSScriptRoot/New-SetupEntry.ps1" -IsolatedFixture -Payload "$run/$product-$nextVersion-Setup-x64.exe" -Destination $next `
        -Version $nextVersion -FileVersion "$nextVersion.0"
    $hash = (Get-FileHash -LiteralPath $next).Hash.ToLowerInvariant()
    if (!$BridgeUpdater) {
        try {
            Set-ItemProperty -LiteralPath $key -Name InstallLocation -Value $payload
            $probe = Start-Process -FilePath "$dir/$previousPrefix.exe" -ArgumentList "moved `"$next`" $hash" -Wait -PassThru -WindowStyle Hidden
            if ($probe.ExitCode -ne 0 -or (Test-Path -LiteralPath "$download/Sidetto.Updater.exe")) { throw '原窗口未能在交接之前识别安装目录变化。' }
            Write-Output '安装位置变化时，在原窗口退出前停止更新。'
        } finally { Set-ItemProperty -LiteralPath $key -Name InstallLocation -Value "$dir\" }
    }
    $actions = if ($BridgeUpdater) { @('busy','cancel','install') } else { @('busy','cancel','mapped','install') }
    foreach ($action in $actions) {
        $mode = @{}
        $arguments = "$action `"$next`" $hash"
        if ($ElevatedHost -and $action -eq 'install') {
            $mode.Verb = 'RunAs'
            $arguments += ' --expect-elevated'
        }
        $hostRun = Start-Process -FilePath "$dir/$previousPrefix.exe" -ArgumentList $arguments @mode -Wait -PassThru -WindowStyle Hidden
        if ($hostRun.ExitCode -ne 0) { throw "交接失败：$action" }
        if ($BridgeUpdater -and (Get-FileHash -LiteralPath "$download/SideStage.Updater.exe").Hash -ne $bridgeHash) {
            throw '交接目录中的更新器与 v0.3.0 正式版不符。'
        }
        $expected = if ($action -eq 'install') { $nextVersion } else { $previousVersion }
        # 通过 UAC 启动宿主时，父测试进程只能直接等待宿主，安装完成由新版的实际启动标记确认。
        if ($action -eq 'install') {
            $deadline = [DateTime]::UtcNow.AddSeconds($(if ($ask) { 180 } else { 60 }))
            while (!(Test-Path -LiteralPath "$dir/restarted.txt") -and [DateTime]::UtcNow -lt $deadline) {
                Start-Sleep -Milliseconds 100
            }
        }
        if ((Get-Content -Raw -LiteralPath "$dir/fixture-only.txt") -ne $expected -or
            (Get-ItemProperty -LiteralPath $key).DisplayVersion -ne $expected -or
            ((Test-Path -LiteralPath "$dir/restarted.txt") -ne ($action -eq 'install'))) { throw "版本或重启状态错误：$action" }
        if ($action -eq 'install' -and !(Select-String -LiteralPath "$download/install.log" -SimpleMatch -Quiet 'Sidetto fixture: visible install progress')) {
            throw '实际写入期间没有观察到带正确标题和配色的可见安装进度。'
        }
        if ($action -eq 'install') {
            $record = Get-ItemProperty -LiteralPath $key
            $wizard = if ($Language -eq 'en-US') { 'en' } else { 'zhcn' }
            if (!$BridgeUpdater -and !(Select-String -LiteralPath "$download/install.log" -SimpleMatch -Quiet "Sidetto fixture: language $wizard")) {
                throw '安装进度没有沿用更新窗口的语言。'
            }
            if ((Get-Content -LiteralPath "$dir/restarted-language.txt" -Raw) -cne $NextLanguage) { throw '重启后未恢复所选语言。' }
            if (!$BridgeUpdater) { Write-Output "安装窗口使用 $Language，重启后使用 $NextLanguage。" }
            if ($record.SidettoPendingDesktopRestart -or $record.SideStagePendingDesktopRestart) {
                throw '更新后仍有未领取的桌面重启请求。'
            }
            if ($previousPrefix -eq 'SideStage' -and ((Test-Path -LiteralPath "$dir/SideStage.exe") -or
                (Test-Path -LiteralPath "$dir/SideStage.Updater.exe"))) { throw '升级后仍有过渡版程序留在安装目录。' }
            $wanted = if ($ask) { 'administrator' } else { 'standard' }
            $actual = Get-Content -Raw -LiteralPath "$dir/restarted.txt"
            if ($VerifyRestartConsent -and $actual -eq 'standard' -and (Test-Path -LiteralPath "$dir/authorization.txt")) {
                $notice = Get-Content -Raw -LiteralPath "$dir/authorization.txt"
                if ($notice -like '已取消 Windows 管理员授权*' -or $notice -like 'Administrator access declined.*') {
                    $wanted = 'standard'
                    Write-Output $notice
                }
            }
            if ($actual -ne $wanted) { throw "重启窗口的权限不符合偏好，预期 $wanted，实际 $actual。" }
            if ((Get-Content -Raw -LiteralPath "$dir/restarted-entry.txt") -cne "$product.exe") { throw '重启入口与安装包名称不符。' }
            Write-Output "已从 $product.exe 重启。"
            Write-Output "重启窗口的权限符合偏好 ($actual)。"
        }
        Write-Output "$action 通过：安装记录、文件内容和重启状态均符合预期。"
    }
} finally {
    if (Test-Path -LiteralPath $preferenceKey) { Remove-Item -LiteralPath $preferenceKey }
    if (Test-Path -LiteralPath $key) {
        $item = Get-ItemProperty -LiteralPath $key
        $uninstall = [IO.Path]::GetFullPath($item.UninstallString.Trim('"'))
        if ($item.InstallLocation.TrimEnd('\') -ne $dir -or [IO.Path]::GetDirectoryName($uninstall) -ne $dir -or
            [IO.Path]::GetFileName($uninstall) -notmatch '^unins\d{3}\.exe$') { throw '卸载路径不属于隔离验收。' }
        $p = Start-Process -FilePath $uninstall -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES' -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -ne 0 -or (Test-Path -LiteralPath $key)) { throw '隔离卸载失败。' }
    }
}
