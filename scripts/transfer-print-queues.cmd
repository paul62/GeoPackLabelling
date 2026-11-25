@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "result=1"

if /i "%~1"=="/?" goto help
if /i "%~1"=="help" goto help
if not "%~3"=="" goto invalid_usage
set "operation=%~1"
if not defined operation set "operation=backup"
if /i not "%operation%"=="backup" if /i not "%operation%"=="restore" goto invalid_usage
if /i "%operation%"=="restore" if "%~2"=="" goto invalid_usage

set "printbrm=%SystemRoot%\System32\spool\tools\PrintBrm.exe"
if exist "%SystemRoot%\Sysnative\spool\tools\PrintBrm.exe" set "printbrm=%SystemRoot%\Sysnative\spool\tools\PrintBrm.exe"
if not exist "%printbrm%" (
    echo PrintBrm.exe is unavailable. This PC needs the Windows Printer Migration tool.
    goto finish
)
if /i "%operation%"=="restore" goto restore

:backup
set "timestamp="
for /f "delims=" %%T in ('powershell.exe -NoLogo -NoProfile -NonInteractive -Command "Get-Date -Format yyyyMMdd-HHmmss-fffffff"') do set "timestamp=%%T"
if not defined timestamp (
    echo Could not generate a backup filename.
    goto finish
)
if "%~2"=="" (
    set "folder=%USERPROFILE%\PrinterBackups\"
    set "filename=%COMPUTERNAME%-PrintQueues-%timestamp%.printerExport"
) else (
    if /i not "%~x2"==".printerExport" goto invalid_usage
    set "folder=%~dp2"
    set "filename=%~nx2"
)

if not exist "%folder%." mkdir "%folder%"
if not exist "%folder%." goto finish
set "archive=%folder%%filename%"
if exist "%archive%" (
    echo Choose a new backup filename. This file already exists:
    echo "%archive%"
    goto finish
)
set "staging=%folder%.printqueues-%timestamp%-%RANDOM%-%RANDOM%.printerExport"
if exist "%staging%" (
    echo A temporary backup with the same name already exists. Try again.
    goto finish
)

echo Exporting the print queues on this PC...
"%printbrm%" -b -f "%staging%"
if not "%ERRORLEVEL%"=="0" goto backup_failed
if not exist "%staging%" goto backup_failed
echo Checking the exported archive...
"%printbrm%" -q -f "%staging%"
if not "%ERRORLEVEL%"=="0" goto backup_failed
rem REN publishes the completed archive in the same directory and fails if it already exists.
ren "%staging%" "%filename%"
if not "%ERRORLEVEL%"=="0" goto backup_failed
echo Saved and readable:
echo "%archive%"
set "result=0"
goto finish

:backup_failed
echo Export failed. Check the PrintBRM output and run from an elevated Command Prompt.
if exist "%staging%" del /q "%staging%"
goto finish

:restore
if /i not "%~x2"==".printerExport" goto invalid_usage
set "archive=%~f2"
if not exist "%archive%" (
    echo Backup file not found:
    echo "%archive%"
    goto finish
)
"%printbrm%" -q -f "%archive%"
if not "%ERRORLEVEL%"=="0" goto finish
"%printbrm%" -r -f "%archive%"
if not "%ERRORLEVEL%"=="0" (
    echo Check the PrintBRM migration events for objects that could not be imported.
    goto finish
)
echo Import completed. Check the queue names and Printing Defaults on this PC.
set "result=0"
goto finish

:invalid_usage
set "result=2"
goto usage

:help
set "result=0"

:usage
echo Run from an elevated Command Prompt.
echo "%~nx0" backup [archive.printerExport]
echo "%~nx0" restore "archive.printerExport"
echo Default backup directory: "%USERPROFILE%\PrinterBackups"

:finish
if "%~1"=="" pause
endlocal & exit /b %result%
