@echo off
setlocal
set "PACKLABELLING_UPDATE_PS=%~dp0scripts\update-local-db.ps1"
if not exist "%PACKLABELLING_UPDATE_PS%" set "PACKLABELLING_UPDATE_PS=%~dp0update-local-db.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%PACKLABELLING_UPDATE_PS%" %*
exit /b %ERRORLEVEL%
