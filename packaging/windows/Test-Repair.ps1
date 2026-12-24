<#
.SYNOPSIS
    生成隔离安装和一次性签名，分别从主程序和独立入口修复另一份程序。
.DESCRIPTION
    使用单独的构建配置、安装标识、快捷方式和本地下载目录。只用本轮生成的测试密钥。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Iscc, [ValidateSet('zh-CN','en-US')][string] $Language = 'zh-CN')
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
$id = [guid]::NewGuid().ToString()
$run = Join-Path $root "artifacts/checks/repair/$id"
$dir = Join-Path $run 'installed'
$payload = Join-Path $run 'payload'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$id}_is1"
$preferences = "HKCU:\Software\Sidetto.Tests\$id"
$wizardLanguage = if ($Language -eq 'en-US') { 'en' } else { 'zhcn' }
$version = '1.0.0'
$installer = Join-Path $run "Sidetto-$version-Setup-x64.exe"
if ((Test-Path -LiteralPath $run) -or (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $preferences)) { throw '测试位置已被占用。' }
$null = New-Item -ItemType Directory -Path "$payload/Artwork/Fonts", "$payload/Licenses", "$run/wizard"
Write-Output "本轮验收目录 $run"
$signer = [Security.Cryptography.RSA]::Create(2048)
try {
    $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
    $options = @('-c','RepairCheck','-r','win-x64','--self-contained','true','-v:q','-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true','-p:DebugType=None',
        '-p:SidettoUpdateRepository=RayFlows/Sidetto','-p:SidettoCnbRepository=fouramstage/Sidetto',
        "-p:SidettoUpdatePublicKey=$public","-p:Version=$version","-p:CustomAfterMicrosoftCommonTargets=$root/tests/RepairFixture/Repair.targets")
    foreach ($project in 'Sidetto.App','Sidetto.Assistant','Sidetto.Updater') {
        & dotnet publish "$root/src/$project" @options -o "$run/$project" '-p:SidettoPublishAgentSeparately=true'
        if ($LASTEXITCODE) { throw "编译失败 $project" }
    }
    Copy-Item -LiteralPath "$run/Sidetto.App/Sidetto.exe", "$run/Sidetto.Updater/Sidetto.Updater.exe" -Destination $payload
    Copy-Item -LiteralPath "$run/Sidetto.Assistant/Sidetto.Assistant.exe" -Destination $payload
    Copy-Item -Path "$run/Sidetto.App/Artwork/Fonts/*" -Destination "$payload/Artwork/Fonts"
    Copy-Item -Path "$run/Sidetto.App/Licenses/*" -Destination "$payload/Licenses"
    & dotnet publish "$root/src/Sidetto.SessionAgent" -c RepairCheck -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$run/agent" -v:q
    if ($LASTEXITCODE) { throw '验收代理编译失败。' }
    Copy-Item -LiteralPath "$run/agent/Sidetto.SessionAgent.exe" -Destination $payload
    $source = [IO.File]::ReadAllText("$PSScriptRoot/Sidetto.iss").Replace('28C18EA6-CBC7-4C56-AFC2-A5307EAD9573', $id).
        Replace('{autoprograms}', "$run\links").Replace('{autodesktop}', "$run\desktop").
        Replace('{autopf}\{#ProductName}', $dir).Replace('..\..\assets\branding\Sidetto.ico', "$root\assets\branding\Sidetto.ico")
    $source = "#define IsolatedFixture`r`n" + $source
    if (!$source.Contains("AppId={{$id}") -or $source -match '\{auto(desktop|programs)\}|28C18EA6') { throw '验收配方隔离失败。' }
    [IO.File]::WriteAllText("$run/fixture.iss", $source, [Text.UTF8Encoding]::new($true))
    & $Iscc /Q /DEnableRepair "/DAppVersion=$version" "/DFileVersion=$version.0" "/DPublishDir=$payload" "/DOutputDirPath=$run/wizard" `
        "/DChineseMessages=$root/artifacts/tooling/ChineseSimplified-6.5.4.isl" "/DLegacyManifest=$PSScriptRoot/LegacyFlatFiles.sha256" "$run/fixture.iss"
    if ($LASTEXITCODE) { throw '编译隔离安装包失败。' }
    $wizard = Join-Path "$run/wizard" (Split-Path $installer -Leaf)
    & "$PSScriptRoot/New-SetupEntry.ps1" -IsolatedFixture -Payload $wizard -Destination $installer -Version $version -FileVersion "$version.0"
    & "$PSScriptRoot/New-InstallManifest.ps1" -Directory $payload -Installer $installer -BuildId ($id.Replace('-','')) -Signer $signer
    $hash = (Get-FileHash -LiteralPath $installer).Hash.ToLowerInvariant()
    $sums = [Text.Encoding]::ASCII.GetBytes("$hash  $(Split-Path $installer -Leaf)`n")
    [IO.File]::WriteAllBytes("$run/SHA256SUMS.txt", $sums)
    [IO.File]::WriteAllBytes("$run/SHA256SUMS.sig", $signer.SignData($sums, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pss))
} finally { $signer.Dispose() }

function Invoke-RepairWindow([string] $Entry, [string] $Mode) {
    $process = Start-Process -FilePath "$dir/$Entry" -ArgumentList $Mode -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$Mode 失败，退出码 $($process.ExitCode)" }
    Write-Output "$Mode 操作完成。"
}

try {
    $setup = Start-Process -FilePath $wizard -ArgumentList "/VERYSILENT /NORESTART /SP- /LANG=$wizardLanguage /DIR=`"$dir`"" -WindowStyle Hidden -Wait -PassThru
    if ($setup.ExitCode -ne 0 -or (Get-ItemProperty -LiteralPath $key).InstallLocation.TrimEnd('\') -ne $dir) { throw '隔离安装失败。' }
    $shortcut = Get-ChildItem -LiteralPath "$run/links" -Filter 'Sidetto *.lnk' | Select-Object -First 1
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut.FullName)
    if ($link.TargetPath -ne "$dir\Sidetto.Updater.exe" -or $link.Arguments -ne '--repair') { throw '独立入口指向错误。' }
    Invoke-RepairWindow 'Sidetto.Updater.exe' 'healthy'
    if ((Get-ItemPropertyValue -LiteralPath $preferences -Name DisplayLanguage) -cne $Language) { throw '独立修复工具未沿用安装语言。' }
    [IO.File]::WriteAllText("$dir/notes.txt", 'keep')
    foreach ($mode in 'standalone','main') {
        $entry = if ($mode -eq 'standalone') { 'Sidetto.Updater.exe' } else { 'Sidetto.exe' }
        $broken = if ($mode -eq 'standalone') { 'Sidetto.exe' } else { 'Sidetto.Updater.exe' }
        [IO.File]::WriteAllText("$dir/$broken", 'test')
        Remove-Item -LiteralPath "$dir/Sidetto.Assistant.exe"
        Remove-Item -LiteralPath "$dir/Artwork/Fonts/HarmonyOS_Sans_SC_Bold.ttf"
        if ($mode -eq 'standalone') {
            Invoke-RepairWindow $entry 'cancel'
            if (Test-Path -LiteralPath "$run/restarted.txt") { throw '取消时发生了安装。' }
        }
        Invoke-RepairWindow $entry $mode
        if (!(Test-Path -LiteralPath "$run/restarted.txt") -or (Get-ItemProperty -LiteralPath $key).DisplayVersion -ne $version -or
            [IO.File]::ReadAllText("$dir/notes.txt") -cne 'keep') { throw '修复后启动、版本或额外文件不符合预期。' }
        if ((Get-Content -LiteralPath "$run/restarted.txt" -Raw) -cne $Language) { throw '修复后丢失了语言设置。' }
        Remove-Item -LiteralPath "$run/restarted.txt"
        foreach ($file in Get-ChildItem -LiteralPath $payload -File -Recurse) {
            $target = Join-Path $dir ([IO.Path]::GetRelativePath($payload,$file.FullName))
            if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw "文件未恢复 $target" }
        }
        Write-Output "已核对 $entry 修复后全部文件。"
    }
} finally {
    if (Test-Path -LiteralPath $preferences) { Remove-Item -LiteralPath $preferences -Recurse -Force }
    if (Test-Path -LiteralPath $key) {
        $item = Get-ItemProperty -LiteralPath $key
        $uninstall = [IO.Path]::GetFullPath($item.UninstallString.Trim('"'))
        if ($item.InstallLocation.TrimEnd('\') -ne $dir -or [IO.Path]::GetDirectoryName($uninstall) -ne $dir -or
            [IO.Path]::GetFileName($uninstall) -notmatch '^unins\d{3}\.exe$') { throw '卸载路径不属于本轮验收。' }
        # 如果验收在模拟主程序损坏时中止，先还原本轮卸载所需的测试入口。
        if ((Get-FileHash -LiteralPath "$payload/Sidetto.exe").Hash -ne (Get-FileHash -LiteralPath "$dir/Sidetto.exe").Hash) {
            Copy-Item -LiteralPath "$payload/Sidetto.exe" -Destination "$dir/Sidetto.exe" -Force
        }
        $result = Start-Process -FilePath $uninstall -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES' -Wait -PassThru -WindowStyle Hidden
        if ($result.ExitCode -ne 0 -or (Test-Path -LiteralPath $key)) { throw '隔离卸载失败。' }
    }
}
