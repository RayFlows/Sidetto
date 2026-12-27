<#
.SYNOPSIS
    将已编译的 Inno 向导封装为单个带交互授权入口的离线安装包。
.DESCRIPTION
    使用 Windows 自带的 Framework 编译器、项目图标及发行版本资源。签名和摘要在入口生成后计算。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Payload, [Parameter(Mandatory)][string] $Destination,
    [Parameter(Mandatory)][string] $Version, [Parameter(Mandatory)][string] $FileVersion,
    [string] $InstalledFiles, [switch] $IsolatedFixture)
$ErrorActionPreference = 'Stop'
$compiler = "$env:SystemRoot/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
$icon = (Get-Item -LiteralPath "$PSScriptRoot/../../assets/branding/Sidetto.ico").FullName
$inputFile = (Get-Item -LiteralPath $Payload).FullName
$entrySource = (Get-Item -LiteralPath (Join-Path $PSScriptRoot 'SetupEntry.cs')).FullName
$Destination = [IO.Path]::GetFullPath($Destination)
if ($inputFile -eq [IO.Path]::GetFullPath($Destination)) { throw '安装入口与内嵌向导不能是同一文件。' }
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-(?:alpha|beta|rc)\.\d+)?$' -or $FileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw '安装入口版本格式不正确。'
}
$metadata = Join-Path ([IO.Path]::GetDirectoryName($inputFile)) ('Version-' + [guid]::NewGuid().ToString('N') + '.cs')
$link = [IO.Path]::ChangeExtension($metadata, 'exe')
$inventory = [IO.Path]::ChangeExtension($metadata, 'sha256')
try {
    $options = @()
    if ($IsolatedFixture) { $options += '/define:ISOLATED_FIXTURE' }
    if ($InstalledFiles) {
        # 迁移时核对实际落盘的程序，清单只来自刚刚打包的目录，不读取用户提供的文件列表。
        $rows = foreach ($file in Get-ChildItem -LiteralPath $InstalledFiles -Recurse -File) {
            $name = [IO.Path]::GetRelativePath($InstalledFiles, $file.FullName)
            "$name|$((Get-FileHash -LiteralPath $file.FullName).Hash)"
        }
        [IO.File]::WriteAllLines($inventory, [string[]]$rows)
        $options += "/resource:$inventory,Sidetto.InstalledFiles"
    }
    & $compiler /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/win32icon:$icon" "/out:$link" "$PSScriptRoot\MigrationLink.cs"
    if ($LASTEXITCODE) { throw '旧更新器兼容入口编译失败。' }
    [IO.File]::WriteAllText($metadata, "[assembly:System.Reflection.AssemblyFileVersion(`"$FileVersion`")]`n[assembly:System.Reflection.AssemblyInformationalVersion(`"$Version`")]")
    & $compiler /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/win32icon:$icon" `
        @options /main:SetupEntry "/resource:$inputFile,Sidetto.InnoSetup" "/resource:$link,Sidetto.MigrationLink" "/out:$Destination" $entrySource `
        "$PSScriptRoot\PersonalMigration.cs" "$PSScriptRoot\DirectoryGuard.cs" $metadata
    if ($LASTEXITCODE) { throw '无法生成安装入口。' }
    $entry = Get-Item -LiteralPath $Destination
    if ($entry.VersionInfo.ProductName -cne 'Sidetto' -or $entry.VersionInfo.FileDescription -cne 'Sidetto Setup' -or
        $entry.VersionInfo.OriginalFilename -cne $entry.Name) { throw '安装入口的名称与 Windows 文件信息不一致。' }
} finally {
    if (Test-Path -LiteralPath $inventory) { Remove-Item -LiteralPath $inventory }
    if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link }
    if (Test-Path -LiteralPath $metadata) { Remove-Item -LiteralPath $metadata }
}
