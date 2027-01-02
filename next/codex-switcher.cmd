@echo off
if exist "%~dp0Switcher.exe" (
    "%~dp0Switcher.exe" %*
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run.ps1" %*
)
exit /b %errorlevel%
