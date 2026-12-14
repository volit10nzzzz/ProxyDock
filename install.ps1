[CmdletBinding()]
param([switch]$SideBySide, [switch]$Codex, [switch]$ChatGPT)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Codex -and $ChatGPT) { throw '请选择日常代理启动或旧版临时增强其中一种入口。' }
$binary = Join-Path $PSScriptRoot 'dist\ProxyDock.exe'
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw '请先运行 build.ps1。' }
$local = [Environment]::GetFolderPath('LocalApplicationData')
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
if (!$local -or !$desktop) { throw '找不到当前用户的程序目录或桌面。' }
$programs = Join-Path $local 'Programs'
$base = Join-Path $programs 'ProxyDock'
$target = $base
$dev = Get-Item -LiteralPath $binary
if ($dev.VersionInfo.ProductName -cne 'ProxyDock' -or $dev.VersionInfo.FileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
    ($dev.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '构建输出不符合预期。' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $binary).Hash
if ($SideBySide) {
    $target = Join-Path $base ('v' + $dev.VersionInfo.FileVersion + '-' + $hash.Substring(0,12))
}
$exe = Join-Path $target 'ProxyDock.exe'
$link = Join-Path $desktop 'ProxyDock.lnk'
$launchArgs = if ($ChatGPT) { '--chatgpt' } elseif ($Codex) { '--codex' } else { '' }
$standard = '发现本机代理，按应用分配与启动'
$fast = '启动或复用 ChatGPT，申请 Codex 远程增强。需 Windows 确认，避开对局。'
$daily = '先准备 Clash，再启动或复用 ChatGPT。无需管理员确认，不改临时路由。'
$caption = if ($ChatGPT) { $daily } elseif ($Codex) { $fast } else { $standard }
foreach ($path in @($programs,$base,$target,$exe,$link)) {
    if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw '目标位置是文件系统链接，已停止安装。'
    }
}
$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($link)
$upgrade = $false
$oldHash = $null
if (Test-Path -LiteralPath $link) {
    $old = $shortcut.TargetPath
    $known = (!$shortcut.Arguments -and $shortcut.Description -ceq $standard) -or
             ($shortcut.Arguments -ceq '--chatgpt' -and $shortcut.Description -ceq $daily) -or
             ($shortcut.Arguments -ceq '--codex' -and $shortcut.Description -ceq $fast)
    if ((!$SideBySide -and $old -ne $exe) -or !$old -or !$known -or
        $old -notmatch ('^' + [regex]::Escape($base) + '\\(?:v\d+\.\d+\.\d+\.\d+-[A-F0-9]{12}\\)?ProxyDock\.exe$') -or
        !(Test-Path -LiteralPath $old -PathType Leaf) -or
        ((Get-Item -LiteralPath (Split-Path $old) -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ((Get-Item -LiteralPath $old -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-Item -LiteralPath $old).VersionInfo.ProductName -cne 'ProxyDock') {
        throw '桌面已有同名快捷方式指向其他目标，已保留原文件。'
    }
    $oldHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $link).Hash
    $upgrade = $old -ne $exe
}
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
if ($upgrade) {
    $previous = Join-Path $target 'ProxyDock-previous.lnk'
    if ((Test-Path -LiteralPath $previous) -and (((Get-Item -LiteralPath $previous -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $previous -Algorithm SHA256).Hash -ne $oldHash)) { throw '请先核实已有快捷方式备份。' }
    if (!(Test-Path -LiteralPath $previous)) { [IO.File]::Copy($link, $previous, $false) }
    if ((Get-FileHash -LiteralPath $previous -Algorithm SHA256).Hash -ne $oldHash -or
        (Get-FileHash -LiteralPath $link -Algorithm SHA256).Hash -ne $oldHash) { throw '原快捷方式发生变化，未更新入口。' }
}
if ($upgrade -or !(Test-Path -LiteralPath $link) -or $shortcut.Arguments -cne $launchArgs) {
    if ($oldHash -and (Get-FileHash -LiteralPath $link -Algorithm SHA256).Hash -ne $oldHash) { throw '快捷方式已变更，请重新核对。' }
    $shortcut.TargetPath = $exe
    $shortcut.Arguments = $launchArgs
    $shortcut.WorkingDirectory = $target
    $shortcut.Description = $caption
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Save()
}
$verify = $wsh.CreateShortcut($link)
if (!(Test-Path -LiteralPath $link) -or $verify.TargetPath -ne $exe -or $verify.Arguments -cne $launchArgs -or
    $verify.Description -cne $caption) { throw '快捷方式校验失败。' }
if($Codex){ Write-Output '桌面入口已选择启动或复用 ChatGPT，并申请远程增强。每次新开启换址仍需本人确认 Windows 提示。' }
if($ChatGPT){ Write-Output '日常入口先等待 Clash，再启动或复用 ChatGPT。不会申请临时路由。' }
Write-Output ('已为当前用户安装 ProxyDock ' + $dev.VersionInfo.FileVersion + '，并核对桌面快捷方式。')
if ($upgrade) { Write-Output '已保留旧程序和原快捷方式备份。现有应用分配和已打开的窗口保持不变。' }
