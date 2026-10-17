@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup-local-db.ps1" %*
if errorlevel 1 (echo Database setup failed.) else (echo Database setup completed.)
pause
