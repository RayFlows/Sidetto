<#
.SYNOPSIS
    将已发布标签的源码和国内下载入口展示在 CNB 的 main 分支。
.DESCRIPTION
    由发版流程在公开附件校验通过后调用。直接从 Git 对象生成首页，不检出标签、不读取本地 README
    或暂存区。镜像提交保留发布标签对应的提交为父提交；不修改标签，不强推，也不接管手工维护的分支。
#>
#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\Av?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(alpha|beta|rc)\.(0|[1-9][0-9]*))?\z')][string] $Tag,
    [Parameter(Mandatory)][ValidatePattern('\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*\z')][string] $GitHubRepository,
    [Parameter(Mandatory)][ValidatePattern('\A(?:[A-Za-z0-9][A-Za-z0-9_.-]*/)+[A-Za-z0-9][A-Za-z0-9_.-]*\z')][string] $CnbRepository
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$env:CNB_TOKEN) { throw '更新镜像首页需要 CNB_TOKEN。' }
$version = $Tag -creplace '^v', ''
if ($CnbRepository -eq 'fouramstage/SideStage' -and [semver]$version -gt [semver]'0.3.0') {
    throw 'SideStage 只保留到 v0.3.0，后续版本请发布到 fouramstage/Sidetto。'
}
$cnb = "https://cnb.cool/$CnbRepository"
$github = "https://github.com/$GitHubRepository"
$marker = 'Sidetto-Release: '

function Get-PublicInstaller([string] $ReleaseTag) {
    <# 正式版与测试版可能使用不同的名称。按公开下载页的实际附件分别生成链接。 #>
    if ($ReleaseTag -cnotmatch '\Av?\d+\.\d+\.\d+(?:-(?:alpha|beta|rc)\.\d+)?\z') { throw '镜像标签无效。' }
    $release = Invoke-RestMethod -Uri "$cnb/-/releases/tags/$ReleaseTag" -Headers @{ Accept = 'application/json' } `
        -MaximumRedirection 0 -TimeoutSec 30 -MaximumRetryCount 2
    & "$PSScriptRoot/Get-ReleaseInstaller.ps1" -Release $release -Tag $ReleaseTag
}

function Get-HomePages([string] $Commit, [string] $MainTag, [string] $StableTag, [string] $PreviewTag) {
    <# 旧客户端仍在读 SideStage 的发行列表。只改首页，保留原来的下载地址。 #>
    if ($CnbRepository -ceq 'fouramstage/SideStage' -and $GitHubRepository -ceq 'RayFlows/Sidetto') {
        return @{
            'README.md' = @'
# SideStage 已更名为 Sidetto

简体中文 · [English](./README.en.md)

项目已迁移至 [Sidetto](https://cnb.cool/fouramstage/Sidetto)。您可以到[国内下载站](https://cnb.cool/fouramstage/Sidetto/-/releases)下载最新版本。遇到问题欢迎到 [GitHub](https://github.com/RayFlows/Sidetto/issues) 反馈。

## 之前装了 SideStage，怎么更新？

在应用里点击「立即检查更新」即可。假如您之前点过「跳过此版本」，也可以在这里重新检查。

这个仓库保留了截至 v0.3.0 的发行版，供旧版用户更新。升级到 v0.3.0 后，重新打开应用，再检查一次更新就可以收到 Sidetto 的后续版本了。

（PS v0.3.0 的安装包还叫 `SideStage-0.3.0-Setup-x64.exe`。直接覆盖安装就好，原来的设置会保留。）
'@
            'README.en.md' = @'
# SideStage is now Sidetto

[简体中文](./README.md) · English

The project has moved to [Sidetto](https://cnb.cool/fouramstage/Sidetto). [Download the latest release](https://cnb.cool/fouramstage/Sidetto/-/releases) or [report an issue on GitHub](https://github.com/RayFlows/Sidetto/issues).

## Already using SideStage?

Choose Check for updates now (立即检查更新) in the app. This also works if you previously skipped the release.

This repository keeps releases through `v0.3.0` so older versions can update. Install `v0.3.0`, reopen the app and check again for later Sidetto releases.

The `v0.3.0` installer is still called `SideStage-0.3.0-Setup-x64.exe`. Installing over your existing copy keeps your settings.
'@
        }
    }
    # 两种语言共用同一次查询的附件，正式版和测试版可能仍沿用不同的文件名。
    $buttons = @()
    $englishButtons = @()
    if ($StableTag) {
        $stableFile = Get-PublicInstaller $StableTag
        $url = "$cnb/-/releases/download/$StableTag/$stableFile"
        $buttons += "**[下载正式版（$StableTag）]($url)**"
        $englishButtons += "**[Download stable ($StableTag)]($url)**"
    }
    if ($PreviewTag) {
        $previewFile = Get-PublicInstaller $PreviewTag
        $url = "$cnb/-/releases/download/$PreviewTag/$previewFile"
        $buttons += "[试用测试版（$PreviewTag）]($url)"
        $englishButtons += "[Try preview ($PreviewTag)]($url)"
    }
    # Sidetto 过渡版的附件仍叫 SideStage。只读取首页对应源码里的产品名，不加载或执行项目。
    $product = if ($StableTag) { $stableFile.Split('-')[0] } else { $previewFile.Split('-')[0] }
    foreach ($projectPath in 'src/Sidetto.App/Sidetto.App.csproj','src/SideStage.App/SideStage.App.csproj') {
        if (!(git ls-tree --name-only $Commit -- $projectPath)) { continue }
        [xml]$project = (git show "${Commit}:$projectPath") -join "`n"
        $name = $project.SelectSingleNode('/Project/PropertyGroup/Product')?.InnerText
        if ($name -cin @('SideStage','Sidetto')) {
            $product = $name
            break
        }
    }
    $pages = @{}
    $pages['README.md'] = @"
$($buttons -join ' · ')

[本版说明与 SHA-256 校验文件]($cnb/-/releases/tag/$MainTag) · [全部发行版]($cnb/-/releases) · [GitHub 开发主仓]($github)

$product 把本机的 Windows RDP 子会话放在独立窗口里，让主桌面继续使用。此页展示的是 **$MainTag** 的源码。
"@
    if (git ls-tree --name-only $Commit -- README.en.md) {
        $pages['README.en.md'] = @"
$($englishButtons -join ' · ')

[Release notes and SHA-256 checksums]($cnb/-/releases/tag/$MainTag) · [All releases]($cnb/-/releases) · [GitHub repository]($github)

This page shows the source code for **$MainTag**.
"@
    }
    foreach ($page in @($pages.Keys)) {
        $original = ''
        if (git ls-tree --name-only $Commit -- $page) {
            $original = (git show "${Commit}:$page") -join "`n"
        }
        # 带图标的新版首页已有居中标题。早期标签可能只有 Markdown 标题，或还没有说明文件。
        if ($original -notmatch '<h1\b') {
            $pages[$page] = "# $product`n`n" + $pages[$page]
            $original = $original -creplace '\A# (SideStage|Sidetto)[ \t]*\n+', ''
        }
        if ($original) { $pages[$page] += "`n`n" + $original }
        if ($CnbRepository -ceq 'fouramstage/Sidetto' -and $GitHubRepository -ceq 'RayFlows/Sidetto') {
            # v0.3.0 发布时两个仓库都还叫 SideStage，只在镜像说明中更新链接。
            $pages[$page] = $pages[$page].Replace('https://cnb.cool/fouramstage/SideStage', $cnb) `
                -creplace '/RayFlows/SideStage\b', '/RayFlows/Sidetto'
        }
    }
    return $pages
}

function New-HomeTree([string] $Commit, [string] $MainTag, [string] $StableTag, [string] $PreviewTag) {
    $pages = Get-HomePages $Commit $MainTag $StableTag $PreviewTag
    $tmp = (New-Item -ItemType Directory -Path ([IO.Path]::Combine([IO.Path]::GetTempPath(), [guid]::NewGuid().ToString('N')))).FullName
    $oldIndex = $env:GIT_INDEX_FILE
    try {
        $env:GIT_INDEX_FILE = Join-Path $tmp 'index'
        $file = Join-Path $tmp 'README.md'
        git read-tree $Commit
        foreach ($page in $pages.Keys) {
            [IO.File]::WriteAllText($file, ($pages[$page].TrimEnd() -replace "`r`n","`n") + "`n", [Text.UTF8Encoding]::new($false))
            $blob = git hash-object -w -- $file
            git update-index --add --cacheinfo "100644,$blob,$page"
        }
        git write-tree
    } finally {
        $env:GIT_INDEX_FILE = $oldIndex
        foreach ($name in 'index','index.lock','README.md') { [IO.File]::Delete((Join-Path $tmp $name)) }
        [IO.Directory]::Delete($tmp)
    }
}

# 使用独立来源的标签，不以当前 HEAD、工作目录或本地同名标签为准。
git fetch --no-tags "$github.git" "refs/tags/$Tag"
$source = git rev-parse --verify 'FETCH_HEAD^{commit}'

# 不同标签可以同时发布。每次推送都只允许快进，遇到并发写入就重读最新首页再按版本比较。
for ($try = 1; $try -le 3; $try++) {
    $tip = git ls-remote --heads "$cnb.git" refs/heads/main
    $parents = @('-p', $source)
    $stable = $null
    $preview = $null
    $primarySource = $source
    if ($tip) {
        git fetch --no-tags "$cnb.git" refs/heads/main
        $previous = git rev-parse --verify 'FETCH_HEAD^{commit}'
        $subject = git show --no-patch --format=%s $previous
        # v0.3.0 的镜像提交仍用旧名称，后续版本可以在原来的分支上继续同步。
        if ($subject -cnotmatch '\A(?:Sidetto|SideStage)-Release: (v?\d+\.\d+\.\d+(?:-(?:alpha|beta|rc)\.\d+)?)\z') {
            throw 'CNB main 不是发布镜像维护的分支，未覆盖。'
        }
        $oldTag = $Matches[1]
        # 旧版镜像只记录主标签和源码，首次同步时也能保留原来的正式版按钮。
        $primarySource = git show -s '--format=%(trailers:key=Release-Commit,valueonly)' $previous | Select-Object -First 1
        if ($primarySource -cnotmatch '^[0-9a-f]{40,64}$') { throw '镜像首页缺少有效的发行提交。' }
        if ($oldTag.Contains('-')) { $preview = $oldTag } else { $stable = $oldTag }
        $previewSource = $primarySource
        if ($stable) {
            $preview = git show -s '--format=%(trailers:key=Preview-Tag,valueonly)' $previous | Select-Object -First 1
            $previewSource = git show -s '--format=%(trailers:key=Preview-Commit,valueonly)' $previous | Select-Object -First 1
        }
        $isPreview = $version.Contains('-')
        $sameChannel = if ($isPreview) { $preview } else { $stable }
        if ($sameChannel) {
            $order = ([semver]$version).CompareTo([semver]($sameChannel -creplace '^v', ''))
            if ($order -lt 0) { return }
            $recordedSource = if ($isPreview) { $previewSource } else { $primarySource }
            if ($order -eq 0 -and $recordedSource -cne $source) { throw '同一版本对应了不同源码，拒绝改写首页。' }
        }
        if ($isPreview -and $stable -and [semver]$version -le [semver]($stable -creplace '^v', '')) { return }
        $parents = @('-p', $previous, '-p', $source)
    }
    if ($version.Contains('-')) {
        $preview = $Tag
        $previewSource = $source
        if (!$stable) { $primarySource = $source }
    } else {
        $stable = $Tag
        $primarySource = $source
        if ($preview -and [semver]($preview -creplace '^v', '') -le [semver]$version) { $preview = $null }
    }
    $primaryTag = if ($stable) { $stable } else { $preview }
    $tree = New-HomeTree $primarySource $primaryTag $stable $preview
    $body = "Release-Commit: $primarySource"
    if ($stable -and $preview) { $body += "`nPreview-Tag: $preview`nPreview-Commit: $previewSource" }
    if ($tip -and (git rev-parse "${previous}^{tree}") -ceq $tree -and
        ((git show -s --format=%b $previous) -join "`n").Trim() -ceq $body) { return }
    $next = git -c user.name=Sidetto -c user.email=mirror@users.noreply.github.com commit-tree $tree @parents -m "$marker$primaryTag" -m $body
    $oldHeader = $env:SIDETTO_CNB_GIT_HEADER
    $env:SIDETTO_CNB_GIT_HEADER = 'Authorization: Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("cnb:$env:CNB_TOKEN"))
    try {
        git --config-env=http.https://cnb.cool/.extraHeader=SIDETTO_CNB_GIT_HEADER -c http.followRedirects=false push "$cnb.git" "${next}:refs/heads/main"
        Write-Output "CNB main 已展示 $primaryTag 的源码，并更新国内下载入口。"
        return
    } catch {
        $now = git ls-remote --heads "$cnb.git" refs/heads/main
        if ($try -eq 3 -or $tip -ceq $now) { throw }
    } finally { $env:SIDETTO_CNB_GIT_HEADER = $oldHeader }
}
