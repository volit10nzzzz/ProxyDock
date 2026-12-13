@echo off
setlocal
pushd "%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File "%~dp0build.ps1"
set "code=%errorlevel%"
if "%code%"=="0" (echo Built dist\ProxyDock.exe) else (echo Build failed. Check the messages above.)
popd
pause
exit /b %code%
