@echo off
rem Double-click friendly wrapper for the Launcher Hub CLI.
rem In a real terminal call bin\hub-cli.exe directly (no pause).
setlocal
cd /d "%~dp0"
"%~dp0bin\hub-cli.exe" %*
set RC=%ERRORLEVEL%
if "%~1"=="" pause
exit /b %RC%
