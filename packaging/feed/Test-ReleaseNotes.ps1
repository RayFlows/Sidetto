<#
.SYNOPSIS
    提醒维护者补全新版的中英文发行说明。旧版保留原文，镜像和客户端仍可照常更新。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Version, [AllowEmptyString()][string] $Notes)

if ([version]($Version.Split('-')[0]) -lt [version]'0.3.2') { return }
$parts = $Notes.Trim().ReplaceLineEndings("`n").Split("`n## English`n", 3, [StringSplitOptions]::TrimEntries)
if ($parts.Length -ne 2 -or !$parts[0] -or !$parts[1] -or $parts[1] -cnotmatch '[a-zA-Z]') {
    Write-Warning "v$Version 的更新日志缺少完整的中英文段落。请在中文和英文正文之间单独写一行 ## English。"
}
