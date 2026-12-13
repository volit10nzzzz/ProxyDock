[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$binary = Join-Path $PSScriptRoot 'dist\ProxyDock.exe'
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw '请先运行 build.ps1。' }
$local = [Environment]::GetFolderPath('LocalApplicationData')
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
if (!$local -or !$desktop) { throw '找不到当前用户的程序目录或桌面。' }
$programs = Join-Path $local 'Programs'
$target = Join-Path $programs 'ProxyDock'
$exe = Join-Path $target 'ProxyDock.exe'
$link = Join-Path $desktop 'ProxyDock.lnk'
foreach ($path in @($programs,$target,$exe,$link)) {
    if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw '目标位置是文件系统链接，已停止安装。'
    }
}
$dev = Get-Item -LiteralPath $binary
if ($dev.VersionInfo.ProductName -cne 'ProxyDock') { throw '构建输出不符合预期。' }
$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($link)
if ((Test-Path -LiteralPath $link) -and ($shortcut.TargetPath -ne $exe -or $shortcut.Arguments)) {
    throw '桌面已有同名快捷方式指向其他目标，已保留原文件。'
}
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $binary).Hash
if (Test-Path -LiteralPath $exe) {
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash -ne $hash) {
        throw '安装目录已存在另一版本。请先关闭程序，将旧版本备份到其他位置后重试。'
    }
}
else {
    [void][IO.Directory]::CreateDirectory($target)
    [IO.File]::Copy($binary, $exe, $false)
}
if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $hash) { throw '程序文件校验失败。' }
if (!(Test-Path -LiteralPath $link)) {
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $target
    $shortcut.Description = '发现本机代理，按应用分配与启动'
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Save()
}
$verify = $wsh.CreateShortcut($link)
if (!(Test-Path -LiteralPath $link) -or $verify.TargetPath -ne $exe -or $verify.Arguments) { throw '快捷方式校验失败。' }
Write-Output '已为当前用户安装 ProxyDock，并核对桌面快捷方式。'
