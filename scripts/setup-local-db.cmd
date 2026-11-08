@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup-local-db.ps1" -EnableSqlAuthentication %*
set "PACKLABELLING_SETUP_EXIT=%ERRORLEVEL%"
if "%PACKLABELLING_SETUP_EXIT%"=="0" (echo Database setup completed.) else (echo Database setup failed.)
pause
exit /b %PACKLABELLING_SETUP_EXIT%
