@echo off
chcp 65001 >nul
setlocal
pushd "%~dp0"

set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell.exe"

"%PS%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
set "BUILD_EXIT=%ERRORLEVEL%"

echo.
if not "%BUILD_EXIT%"=="0" echo O build falhou com codigo %BUILD_EXIT%. Leia a mensagem acima.
popd
pause
exit /b %BUILD_EXIT%
