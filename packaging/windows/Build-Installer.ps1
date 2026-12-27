<#
.SYNOPSIS
    构建可离线安装的 Sidetto Windows x64 试装包。
.DESCRIPTION
    需要 .NET 10 SDK 和 Inno Setup 6.5 或以上的 6.x 编译器。每次发布到独立目录，
    将主程序、助手、会话代理和更新器分别打成独立可执行文件，核对用户实际看到的目录后才打包。
    字体与授权文件保持外置。仅构建本地产物，不上传、不安装。
.PARAMETER UpdateRepository
    可选的公开 GitHub 发布仓库，格式为 owner/repo；与国内源均留空时生成离线试装版。
.PARAMETER CnbRepository
    CNB 公开仓库路径，允许子组织。官方发行包默认使用 fouramstage/Sidetto。
    测试旧版更新时可以指定 fouramstage/SideStage。离线试装包不联网。
.PARAMETER UpdateSigningThumbprint
    联网发行包必填。使用当前用户证书库的 RSA 签名证书，私钥不进入输出目录；
    可用 SIDETTO_UPDATE_SIGNER 环境变量复用同一指纹。离线试装不需要证书。
.PARAMETER CachedTrial
    仅使用已有的语言文件和本机 NuGet 缓存。将试装包放在新的构建编号目录，保留同版本的对照包。
#>
[CmdletBinding()]
param(
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(alpha|beta|rc)\.(0|[1-9][0-9]*))?$')]
    [string] $Version = '0.1.0',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$')]
    [string] $UpdateRepository,
    [string] $Iscc = 'ISCC.exe',
    [switch] $KeepTrialClient,
    [switch] $CachedTrial,
    [ValidateLength(3, 255)]
    [ValidatePattern('\A(?:[A-Za-z0-9][A-Za-z0-9_.-]*/)+[A-Za-z0-9][A-Za-z0-9_.-]*\z')]
    [string] $CnbRepository,
    [string] $UpdateSigningThumbprint = ($env:SIDETTO_UPDATE_SIGNER ?? $env:SIDESTAGE_UPDATE_SIGNER)
)
$ErrorActionPreference = 'Stop'
# 只给官方 GitHub 发行包配对已确认的国内镜像，避免开发包或派生项目误查官方版本。
if ($UpdateRepository -in @('RayFlows/SideStage','RayFlows/Sidetto') -and !$PSBoundParameters.ContainsKey('CnbRepository')) {
    $CnbRepository = 'fouramstage/Sidetto'
}
$root = (Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
$compiler = (Get-Command $Iscc -CommandType Application -ErrorAction Stop).Source
$numericVersion = ($Version -split '-')[0] + '.0'
$parts = $Version -csplit '[-.]'
if (@($parts[0..2] | Where-Object { [long]$_ -gt 65535 }).Length -or
    ($parts.Length -gt 3 -and ($parts[3] -cnotin @('alpha', 'beta', 'rc') -or [long]$parts[4] -gt [int]::MaxValue))) {
    throw '版本需符合 Windows 文件版本范围和发行渠道约定。'
}
# 离线试装不能覆盖同版本已签名的发行文件。只有配置发布源的构建进入 releases。
$release = if ($UpdateRepository -or $CnbRepository) { Join-Path $root "artifacts/releases/$Version" }
    else { Join-Path $root "artifacts/trials/installers/$Version" }
if (($KeepTrialClient -or $CachedTrial) -and ($UpdateRepository -or $CnbRepository)) { throw '试用选项只适用于本地离线构建。' }
$buildRoot = Join-Path $root 'artifacts/build/installer'
$buildId = [guid]::NewGuid().ToString('N')
if ($CachedTrial) {
    $release = Join-Path $release $buildId
    if (Test-Path -LiteralPath $release) { throw '本轮试装包目录已存在。' }
}
$stage = Join-Path $buildRoot $buildId
$publish = Join-Path $stage 'app'
$agentPublish = Join-Path $stage 'agent'
$workerPublish = Join-Path $stage 'updater'
$publicKey = ''
if ($UpdateRepository -or $CnbRepository) {
    if ($UpdateSigningThumbprint -notmatch '\A[0-9A-Fa-f]{40}\z') { throw '联网发行包必须指定固定的更新签名证书指纹（见 README）。' }
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$UpdateSigningThumbprint"
    $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
    try {
        if (!$cert.HasPrivateKey -or !$rsa -or $rsa.KeySize -lt 2048) { throw '更新签名需要带私钥的 RSA 证书（至少 2048 位）。' }
        $publicKey = [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo())
    } finally { if ($rsa) { $rsa.Dispose() } }
}
$null = New-Item -ItemType Directory -Force -Path $release, $publish

# 语言文件锁定到构建工具的版本并校验摘要；终端用户安装时不需要网络。
$language = Join-Path $root 'artifacts/tooling/ChineseSimplified-6.5.4.isl'
if (-not (Test-Path -LiteralPath $language)) {
    if ($CachedTrial) { throw '本地缺少安装向导语言文件。' }
    $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $language)
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 45 -Uri 'https://raw.githubusercontent.com/jrsoftware/issrc/is-6_5_4/Files/Languages/Unofficial/ChineseSimplified.isl' -OutFile $language
}
if ((Get-FileHash -LiteralPath $language).Hash -ne 'FC1DBF303559CFEFD47CF59EEC7F1AD1C5FC6266EF8FA64569C13BC754ADFEB4') {
    throw '安装向导语言文件的 SHA-256 不匹配。'
}

$project = Join-Path $root 'src/Sidetto.App/Sidetto.App.csproj'
$publishArgs = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
    '-p:PublishDocumentationFiles=false', "-p:Version=$Version", '-p:DebugType=None', '-p:DebugSymbols=false')
if ($CachedTrial) {
    # 仅提供一个本次新建的空目录作为还原源，未缓存的依赖直接报告缺失。
    $cacheSource = [IO.Directory]::CreateDirectory((Join-Path $stage 'empty-source')).FullName
    $publishArgs += @("-p:RestoreSources=$cacheSource", '-p:NuGetAudit=false')
}
& dotnet publish $project @publishArgs -o $publish '-p:SidettoPublishAgentSeparately=true' `
    "-p:SidettoUpdateRepository=$UpdateRepository" "-p:SidettoCnbRepository=$CnbRepository" "-p:SidettoUpdatePublicKey=$publicKey"
if ($LASTEXITCODE -ne 0) { throw 'Sidetto 发布失败。' }

# 助手与主程序共用窗口代码和安装目录下的字体，发布时仅取独立入口。
& dotnet publish (Join-Path $root 'src/Sidetto.Assistant') @publishArgs -o "$stage/assistant" '-p:SidettoPublishAgentSeparately=true'
if ($LASTEXITCODE) { throw '子会话助手发布失败。' }
Copy-Item -LiteralPath "$stage/assistant/Sidetto.Assistant.exe" -Destination $publish

# 代理需要在另一个 Windows 会话独立启动；它自带运行时，只复制这个可执行文件。
$agentProject = Join-Path $root 'src/Sidetto.SessionAgent/Sidetto.SessionAgent.csproj'
& dotnet publish $agentProject @publishArgs -o $agentPublish
if ($LASTEXITCODE -ne 0) { throw '会话代理发布失败。' }
Copy-Item -LiteralPath (Join-Path $agentPublish 'Sidetto.SessionAgent.exe') -Destination $publish
# 更新器需要在主程序退出后独立存活，不可借用即将被覆盖的安装目录中的运行库。
& dotnet publish (Join-Path $root 'src/Sidetto.Updater/Sidetto.Updater.csproj') @publishArgs `
    "-p:SidettoUpdateRepository=$UpdateRepository" "-p:SidettoCnbRepository=$CnbRepository" "-p:SidettoUpdatePublicKey=$publicKey" -o $workerPublish
if ($LASTEXITCODE -ne 0) { throw '独立更新器发布失败。' }
Copy-Item -LiteralPath (Join-Path $workerPublish 'Sidetto.Updater.exe') -Destination $publish
& (Join-Path $PSScriptRoot 'Test-PublishLayout.ps1') -Directory $publish

$repairOptions = @()
if ($publicKey -and $UpdateRepository -eq 'RayFlows/Sidetto' -and $CnbRepository -eq 'fouramstage/Sidetto') {
    $repairOptions += '/DEnableRepair'
}
$guard = Join-Path $stage 'Sidetto.DirectoryGuard.exe'
& "$env:SystemRoot/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 "/out:$guard" "$PSScriptRoot\DirectoryGuard.cs"
if ($LASTEXITCODE) { throw '安装目录检查程序编译失败。' }
& $compiler '/Q' @repairOptions "/DDirectoryGuard=$guard" "/DAppVersion=$Version" "/DFileVersion=$numericVersion" "/DPublishDir=$publish" `
    "/DOutputDirPath=$stage" "/DChineseMessages=$language" (Join-Path $PSScriptRoot 'Sidetto.iss')
if ($LASTEXITCODE -ne 0) { throw '生成安装包失败。' }
# 过渡版按附件前缀选择重启入口，须与主程序文件名一致。
$installerName = "Sidetto-$Version-Setup-x64.exe"
& "$PSScriptRoot/New-SetupEntry.ps1" -Payload (Join-Path $stage $installerName) -Destination (Join-Path $release $installerName) `
    -Version $Version -FileVersion $numericVersion -InstalledFiles $publish
$installer = Get-Item -LiteralPath (Join-Path $release $installerName)
$digest = (Get-FileHash -LiteralPath $installer.FullName).Hash.ToLowerInvariant()
"$digest  $($installer.Name)" | Set-Content -Encoding ASCII -LiteralPath (Join-Path $release 'SHA256SUMS.txt')
$sig = Join-Path $release 'SHA256SUMS.sig'
$manifest = @{ Directory = $publish; Installer = $installer.FullName; BuildId = $buildId }
if ($publicKey) {
    $signer = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
    try {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $release 'SHA256SUMS.txt'))
        [IO.File]::WriteAllBytes($sig, $signer.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pss))
        & "$PSScriptRoot/New-InstallManifest.ps1" @manifest -Signer $signer
    } finally { $signer.Dispose() }
} else {
    if (Test-Path -LiteralPath $sig) { Remove-Item -LiteralPath $sig }
    & "$PSScriptRoot/New-InstallManifest.ps1" @manifest
}
if ($KeepTrialClient) {
    # 保留进入安装包的同一套文件，不再单独编译一份可能存在差异的可执行程序。
    $client = Join-Path $release $(if ($CachedTrial) { 'client' } else { "client-$buildId" })
    if (Test-Path -LiteralPath $client) { throw '本轮试用目录已存在。' }
    Copy-Item -LiteralPath $publish -Destination $client -Recurse
    Write-Output "试用程序：$client/Sidetto.exe"
}
# 安装包与校验文件已成功写出，只移除本轮创建的暂存目录；失败的现场保留供诊断。
$completed = (Resolve-Path -LiteralPath $stage).ProviderPath
if ((Split-Path $completed -Parent) -ne (Resolve-Path -LiteralPath $buildRoot).ProviderPath -or
    (Split-Path $completed -Leaf) -cne $buildId -or ((Get-Item -LiteralPath $completed).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "打包完成，但暂存目录不属于本轮构建，未清理：$completed"
}
Remove-Item -LiteralPath $completed -Recurse -Force
Write-Output "安装包：$($installer.FullName)"
