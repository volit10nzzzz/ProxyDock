[CmdletBinding()]
param([switch]$Test, [switch]$LocalCheck, [switch]$FormsTest)
if ($FormsTest) { $Test = $true }
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location -LiteralPath $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (!(Test-Path -LiteralPath $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
    $csc = Join-Path $framework 'csc.exe'
    if (!(Test-Path -LiteralPath $csc)) { throw '请在已安装 .NET Framework 4.8 的 Windows 上构建。' }
    foreach ($name in @('dist','out')) {
        if ((Test-Path -LiteralPath $name) -and ((Get-Item -LiteralPath $name -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw '输出目录不能是链接。'
        }
        [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot $name))
    }
    $base = @('/nologo','/utf8output','/codepage:65001','/optimize+','/platform:anycpu','/warn:4','/warnaserror+')
    $refs = @('/r:System.Drawing.dll','/r:System.Runtime.Serialization.dll','/r:Microsoft.CSharp.dll',
        '/r:System.Web.Extensions.dll','/r:System.ServiceProcess.dll','/r:System.Xaml.dll',"/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\PresentationCore.dll",
        "/r:$framework\WPF\PresentationFramework.dll")
    & $csc @base /target:exe /out:out\Icon.exe /r:System.Drawing.dll tools\Icon.cs
    if ($LASTEXITCODE -ne 0) { throw '图标生成程序编译失败。' }
    & .\out\Icon.exe 'out\ProxyDock.ico'
    if ($LASTEXITCODE -ne 0) { throw '图标生成失败。' }
    $resources = @('/resource:src\Main.xaml,ProxyDock.UI','/resource:out\ProxyDock.ico,ProxyDock.Icon',
        '/win32icon:out\ProxyDock.ico','/win32manifest:src\app.manifest')
    $files = @(Get-ChildItem -LiteralPath src -File -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName })
    & $csc @base @refs @resources /target:winexe /out:out\ProxyDock.exe /main:ProxyDock.Program @files
    if ($LASTEXITCODE -ne 0) { throw '应用编译失败。' }
    if ($Test) {
        & $csc @base @refs /target:exe /out:out\CoreTests.exe /main:ProxyDock.CoreTests @files tests\CoreTests.cs
        if ($LASTEXITCODE -ne 0) { throw '核心测试编译失败。' }
        & .\out\CoreTests.exe
        if ($LASTEXITCODE -ne 0) { throw '核心测试未通过。' }
        & $csc @base @refs /target:exe /out:out\RemoteTests.exe /main:ProxyDock.RemoteTests @files tests\RemoteTests.cs tests\LeaseTests.cs
        if ($LASTEXITCODE -ne 0) { throw '增强模式测试编译失败。' }
        & .\out\RemoteTests.exe --packaged .\out\ProxyDock.exe
        if ($LASTEXITCODE -ne 0) { throw '增强模式离线检查未通过。' }
    }
    if ($Test -or $LocalCheck) {
        & $csc @base @refs @resources /target:exe /out:out\DesktopTests.exe /main:ProxyDock.DesktopTests @files tests\DesktopTests.cs tests\RemoteTests.cs tests\LeaseTests.cs
        if ($LASTEXITCODE -ne 0) { throw '界面检查编译失败。' }
        if ($Test) {
            if ($FormsTest) { & .\out\DesktopTests.exe --forms }
            else { & .\out\DesktopTests.exe }
            if ($LASTEXITCODE -ne 0) { throw '界面检查未通过。' }
        }
        if ($LocalCheck) {
            & .\out\DesktopTests.exe --local
            if ($LASTEXITCODE -ne 0) { throw '本机检查失败。' }
        }
    }
    Copy-Item -LiteralPath '.\out\ProxyDock.exe' -Destination '.\dist\ProxyDock.exe' -Force
    Write-Output 'OK  dist\ProxyDock.exe'
}
finally { Pop-Location }
