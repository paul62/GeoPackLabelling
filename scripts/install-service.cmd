@echo off
setlocal
set "PACKLABELLING_INSTALL_PS=%~dp0scripts\install-service.ps1"
if not exist "%PACKLABELLING_INSTALL_PS%" set "PACKLABELLING_INSTALL_PS=%~dp0install-service.ps1"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%PACKLABELLING_INSTALL_PS%" %*
set "PACKLABELLING_INSTALL_EXIT=%ERRORLEVEL%"
if not "%PACKLABELLING_INSTALL_EXIT%"=="0" pause
exit /b %PACKLABELLING_INSTALL_EXIT%
