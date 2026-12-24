<#
.SYNOPSIS
    用两个临时目录和随机 HKCU 项模拟旧版更新入口、全机记录及用户文件，不启动安装程序或修改真实安装。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $SetupEntry, [Parameter(Mandatory)][string] $Directory)
$ErrorActionPreference = 'Stop'
$token = [guid]::NewGuid().ToString('N')
$record = "Software\Sidetto.Tests\Migration-$token"
$machineKey = "Software\Sidetto.Tests\Machine-$token"
$run = Join-Path $PSScriptRoot "../../artifacts/checks/migration/$token"
$old = [IO.Directory]::CreateDirectory("$run/Old Sidetto").FullName
$new = [IO.Directory]::CreateDirectory("$run/New Sidetto").FullName
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Get-Item -LiteralPath $SetupEntry).FullName))
$migration = $assembly.GetType('PersonalMigration', $true)
$route = $migration.GetMethod('RouteUpdate', [Reflection.BindingFlags]'Static,NonPublic')
$capture = $migration.GetMethod('Capture', [Reflection.BindingFlags]'Static,NonPublic')
$ready = $migration.GetMethod('ReadyForMove', [Reflection.BindingFlags]'Instance,NonPublic')
$complete = $migration.GetMethod('Complete', [Reflection.BindingFlags]'Instance,NonPublic')
$hive = [Microsoft.Win32.Registry]::CurrentUser
if ($hive.OpenSubKey($record) -or $hive.OpenSubKey($machineKey)) { throw '隔离标识已占用。' }
$machine = $hive.CreateSubKey($machineKey)
try {
    $version = (Get-Item -LiteralPath $SetupEntry).VersionInfo.ProductVersion
    $fixture = [IO.Path]::GetFullPath("$run/Old.cs")
    [IO.File]::WriteAllText($fixture, @'
using System.Reflection;
[assembly: AssemblyProduct("Sidetto")]
[assembly: AssemblyFileVersion("0.4.0.0")]
[assembly: AssemblyInformationalVersion("0.4.0-beta.1")]
internal class OldProgram { static int Main() { return 1; } }
'@)
    foreach ($name in 'Sidetto.exe','Sidetto.Assistant.exe','unins003.exe') {
        & "$env:SystemRoot/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe "/out:$old\$name" $fixture
        if ($LASTEXITCODE) { throw '隔离旧版编译失败。' }
    }
    $log = [Text.Encoding]::ASCII.GetBytes(('Inno Setup Uninstall Log (b) 64-bit'.PadRight(64,[char]0) + '{28C18EA6-CBC7-4C56-AFC2-A5307EAD9573}'.PadRight(64,[char]0)))
    [IO.File]::WriteAllBytes("$old/unins003.dat", $log)
    $null = [IO.Directory]::CreateDirectory("$old/Licenses")
    foreach ($name in 'unins000.exe','Keep.txt','Sidetto.Updater.exe','Licenses/UpdateSources.txt') {
        Set-Content -LiteralPath "$old/$name" -Value 'user file' -NoNewline
    }
    Copy-Item -LiteralPath "$Directory/Licenses/Sidetto-LICENSE.txt" -Destination "$old/Licenses"
    Copy-Item -LiteralPath "$Directory/Artwork" -Destination $old -Recurse
    $manual = [IO.Directory]::CreateDirectory("$run/manual").FullName
    foreach ($item in Get-ChildItem -LiteralPath $old) { Copy-Item -LiteralPath $item.FullName -Destination $manual -Recurse }
    $target = $machine.CreateSubKey($record)
    $target.SetValue('InstallLocation', $new)
    $target.SetValue('DisplayVersion', $version)
    $target.Dispose()
    $request = [object[]]@([string[]]@('/SILENT', '/SIDETTOUPDATE=1', "/DIR=$old"), $old, $null)
    if (!$route.Invoke($null, $request) -or $request[0].Length -ne 2 -or $request[0] -match '^/DIR=') { throw '首次迁移沿用了个人目录。' }
    $request = [object[]]@([string[]]@('/SILENT', "/DIR=$new"), $old, $new)
    if ($route.Invoke($null, $request) -or $request[0].Length -ne 2) { throw '全机更新丢失安装位置。' }
    $rejected = $false
    try { $null = $route.Invoke($null, [object[]]@([string[]]@('/DIR=X:\NotRegistered'), $old, $new)) }
    catch { $rejected = $_.Exception.GetBaseException() -is [IO.InvalidDataException] }
    if (!$rejected) { throw '接受了未登记的路径。' }
    foreach ($dir in $old, $manual) {
        $legacy = $dir -eq $old
        $personal = $hive.CreateSubKey($record)
        $personal.SetValue('InstallLocation', $dir)
        $personal.SetValue('DisplayVersion', '0.4.0-beta.1')
        $personal.SetValue('UninstallString', ('"' + $dir + '\unins003.exe"'))
        $personal.Dispose()
        $before = $capture.Invoke($null, @($hive, $record, $false))
        if (!$ready.Invoke($before, @())) { throw '完整旧版没有通过迁移预检。' }
        if ($legacy) {
            if ($complete.Invoke($before, @($machine, $true))) { throw '安装取消后仍清理了旧版。' }
            foreach ($item in Get-ChildItem -LiteralPath $Directory) { Copy-Item -LiteralPath $item.FullName -Destination $new -Recurse }
            [IO.File]::AppendAllText("$new/Licenses/UpdateSources.txt", 'broken')
            if ($complete.Invoke($before, @($machine, $false))) { throw '新文件校验失败后仍清理了旧版。' }
            Copy-Item -LiteralPath "$Directory/Licenses/UpdateSources.txt" -Destination "$new/Licenses/UpdateSources.txt" -Force
            $lock = [IO.File]::OpenRead("$old/Sidetto.Assistant.exe")
            try {
                $blocked = $false
                try { $null = $ready.Invoke($before, @()) }
                catch { $blocked = $_.Exception.GetBaseException() -is [IO.IOException] }
                if (!$blocked) { throw '迁移预检没有识别助手占用。' }
                $blocked = $false
                try { $null = $complete.Invoke($before, @($machine, $false)) }
                catch { $blocked = $_.Exception.GetBaseException() -is [IO.IOException] }
                if (!$blocked -or !(Test-Path -LiteralPath "$old/Sidetto.exe") -or !(Test-Path -LiteralPath "$old/unins003.dat")) { throw '文件占用时未保留旧版。' }
            } finally { $lock.Dispose() }
            $changed = $hive.OpenSubKey($record, $true)
            $changed.SetValue('InstallLocation', $new)
            if ($complete.Invoke($before, @($machine, $false))) { throw '清理了已经变化的个人记录。' }
            $changed.SetValue('InstallLocation', $old)
            $changed.Dispose()
            [IO.File]::WriteAllText("$old/unins003.dat", 'not this app')
            if ($complete.Invoke($before, @($machine, $false))) { throw '卸载器归属核对失败。' }
            [IO.File]::WriteAllBytes("$old/unins003.dat", $log)
        }
        if (!$complete.Invoke($before, @($machine, $legacy)) -or $hive.OpenSubKey($record)) { throw '旧版安装迁移失败。' }
        if ($legacy) {
            if ((Get-Item -LiteralPath "$dir/Sidetto.exe").VersionInfo.FileDescription -ne 'Sidetto Migration Link') { throw '重启转交入口错误。' }
        } elseif (Test-Path -LiteralPath "$dir/Sidetto.exe") { throw '手动更新后留下了旧主程序。' }
        foreach ($name in 'unins003.dat','unins003.exe','Sidetto.Assistant.exe','Artwork','Licenses/Sidetto-LICENSE.txt') {
            if (Test-Path -LiteralPath "$dir/$name") { throw "遗留的旧文件：$name" }
        }
        foreach ($name in 'unins000.exe','Keep.txt','Sidetto.Updater.exe','Licenses/UpdateSources.txt') {
            if ((Get-Content -LiteralPath "$dir/$name" -Raw) -ne 'user file') { throw "用户文件被清理：$name" }
        }
    }
    Write-Output '个人版迁移通过：换目录、重启转交、占用、登记变化、卸载器归属、取消、文件损坏和用户文件保留。'
} finally {
    $machine.Dispose()
    $hive.DeleteSubKey($record, $false)
    $hive.DeleteSubKeyTree($machineKey, $false)
}
