<#
.SYNOPSIS
    安装、更新交接及修复验收共用的临时向导。只返回隔离配方，不能用于生成正式安装包。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][guid] $Id, [Parameter(Mandatory)][ValidateSet('installer','handoff','repair')][string] $Trial)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
$run = Join-Path $root "artifacts/checks/$Trial/$Id"
$releaseId = '28C18EA6-CBC7-4C56-AFC2-A5307EAD9573'
if ($Id -eq [guid]::Empty -or $Id -eq [guid]$releaseId -or !(Test-Path -LiteralPath $run -PathType Container)) {
    throw '缺少本轮独立的验收标识或临时目录。'
}
$dir = Join-Path $run 'installed'
$programs = '{app}\links\start'
$desktop = '{app}\links\desktop'
if ($Trial -eq 'installer') {
    $dir = Join-Path $run 'Sidetto 试装'
    $programs = Join-Path $run 'links/start'
    $desktop = Join-Path $run 'links/desktop'
} elseif ($Trial -eq 'repair') {
    $programs = Join-Path $run 'links'
    $desktop = Join-Path $run 'desktop'
}
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Sidetto.iss')).Replace($releaseId, $Id.ToString()).
    Replace('{autoprograms}', $programs).Replace('{autodesktop}', $desktop).
    Replace('{autopf}\{#ProductName}', $dir).Replace('..\..\assets\branding\Sidetto.ico', (Join-Path $root 'assets/branding/Sidetto.ico'))
# 重启由各测试宿主单独核对。即使向导意外进入交互状态，也不要打开实际客户端。
$source = "#define IsolatedFixture`r`n" + ($source -replace '(?ms)^\[Run\].*?(?=^\[CustomMessages\])', '')
if (!$source.Contains("AppId={{$Id}") -or !$source.Contains("DefaultDirName=$dir") -or
    $source -notmatch '(?m)^#ifdef IsolatedFixture\s+PrivilegesRequired=lowest\s+#else\s+PrivilegesRequired=admin\s+#endif' -or
    $source -match '(?m)^\[Run\]|\{auto(desktop|programs|pf)\}|28C18EA6') {
    throw '无法确认安装标识、权限和快捷方式已隔离，请检查验收配方。'
}
return $source
