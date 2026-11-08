@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\check-connections.ps1" -SkipPlc -SkipRemote %*
if errorlevel 1 echo Local database check failed. Read the console and ConnectionReports JSON.
pause
