@echo off
chcp 65001 >nul
if not exist "%~dp0WinForms\PackLabelling.WinForms.exe" (
  echo Unpack the complete release ZIP first.
  pause
  exit /b 1
)
start "" "%~dp0WinForms\PackLabelling.WinForms.exe" --configure-label-printers
