# -*- coding: utf-8 -*-
Unicode true
!include MUI2.nsh
!include LogicLib.nsh
!include FileFunc.nsh
!include x64.nsh
!include WinVer.nsh
!include nsDialogs.nsh
!ifndef APP_VERSION
!error "APP_VERSION required"
!endif
Name "PackLabelling ${APP_VERSION}"
OutFile "${OUTPUT_FILE}"
InstallDir "$PROGRAMFILES64\PackLabelling"
InstallDirRegKey HKLM "Software\PackLabelling" "InstallDirectory"
RequestExecutionLevel admin
SetCompressor lzma
SetCompressorDictSize 16
AllowSkipFiles off
CRCCheck force
ShowInstDetails show
ShowUninstDetails show
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=1049 "ProductName" "PackLabelling"
VIAddVersionKey /LANG=1049 "FileDescription" "Полная автономная установка PackLabelling и SQL Server Express"
VIAddVersionKey /LANG=1049 "FileVersion" "${APP_VERSION}"
Var StationId
Var StationInput
Var SqlLicenseAccepted
Var Parameters
Var PhaseResult
Var PreparedThisRun
Var SetupMutex
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Установка PackLabelling"
!define MUI_WELCOMEPAGE_TEXT "Программа управления маркировкой рулонов и поддонов.$\r$\n$\r$\nВ один установщик включены приложения Windows, служба оборудования и SQL Server Express с настройкой локальной базы.$\r$\n$\r$\nИнтернет при установке не требуется. Закройте программу и завершите маркировку перед обновлением."
!insertmacro MUI_PAGE_WELCOME
!define MUI_LICENSEPAGE_TEXT_TOP "Для установки входящего в комплект SQL Server Express примите условия Microsoft."
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
Page custom StationPage StationLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_NOAUTOCLOSE
!define MUI_FINISHPAGE_TEXT "Программа, локальная база и служба оборудования настроены.$\r$\n$\r$\nПервый запуск работает в имитации. До производственной работы настройте связь с ПЛК, принтерами и ERP.$\r$\n$\r$\nДанные подключения SQL доступны администратору в Service\LocalConfig\database-credentials.json внутри папки установки."
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "Russian"
!macro AcquireSetupMutex
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\PackLabelling.Setup") p .r0 ?e'
  Pop $1
  StrCpy $SetupMutex $0
  ${If} $0 == "0"
  ${OrIf} $1 == "183"
    SetErrorLevel 2
    MessageBox MB_ICONEXCLAMATION "Другая установка или удаление PackLabelling уже выполняется." /SD IDOK
    Quit
  ${EndIf}
!macroend
Function .onInit
  !insertmacro AcquireSetupMutex
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Требуется Windows x64."
    SetErrorLevel 2
    Quit
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "Требуется Windows 10/11 x64 или Windows Server 2019 и новее."
    SetErrorLevel 2
    Quit
  ${EndIf}
  SetRegView 64
  SetShellVarContext all
  StrCpy $PreparedThisRun "0"
  StrCpy $SqlLicenseAccepted "1"
  ${GetParameters} $Parameters
  ClearErrors
  ${GetOptions} $CMDLINE "/D=" $0
  ${If} ${Errors}
    ReadRegStr $0 HKLM "Software\PackLabelling" "InstallDirectory"
    ${If} $0 != ""
      StrCpy $INSTDIR $0
    ${EndIf}
  ${EndIf}
  ${If} ${Silent}
    StrCpy $SqlLicenseAccepted "0"
    ClearErrors
    ${GetOptions} $Parameters "/ACCEPTSQLLICENSE=" $SqlLicenseAccepted
    ${If} $SqlLicenseAccepted != "1"
      SetErrorLevel 2
      Quit
    ${EndIf}
  ${EndIf}
  ReadRegStr $StationId HKLM "Software\PackLabelling" "StationId"
  ${If} $StationId == ""
    ReadEnvStr $StationId COMPUTERNAME
    StrCpy $StationId "station-$StationId"
  ${EndIf}
  ClearErrors
  ${GetOptions} $Parameters "/STATIONID=" $0
  ${IfNot} ${Errors}
    StrCpy $StationId $0
  ${EndIf}
FunctionEnd
Function StationPage
  !insertmacro MUI_HEADER_TEXT "Рабочее место" "Идентификатор станции сохраняется вместе с историей печати."
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 8u 100% 34u "Введите уникальное имя этого ПК: латинские буквы, цифры, точка, дефис или подчёркивание. Существующий идентификатор при обновлении сохраняется."
  Pop $0
  ${NSD_CreateText} 0 48u 100% 18u "$StationId"
  Pop $StationInput
  nsDialogs::Show
FunctionEnd
Function StationLeave
  ${NSD_GetText} $StationInput $StationId
  ${If} $StationId == ""
    MessageBox MB_ICONEXCLAMATION "Укажите идентификатор рабочего места."
    Abort
  ${EndIf}
FunctionEnd
Section "Полная установка" SEC_MAIN
  SectionIn RO
  AddSize 8388608
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File /oname=complete-install.ps1 "${DRIVER_FILE}"
  DetailPrint "Проверка состояния оборудования и сохранение прежней установки..."
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\complete-install.ps1" -Action Prepare -InstallDirectory "$INSTDIR" -StationId "$StationId"'
  Pop $PhaseResult
  ${If} $PhaseResult != "0"
    SetErrorLevel 1
    Abort "Подготовка не выполнена. Закройте программу, приостановите маркировку и проверьте журнал установки."
  ${EndIf}
  StrCpy $PreparedThisRun "1"
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File /r "${PAYLOAD_DIR}\*.*"
  SetOutPath "$PLUGINSDIR"
  SetCompress off
  File /oname=SqlExpressMedia.exe "${SQL_MEDIA}"
  SetCompress auto
  DetailPrint "Установка SQL Server Express и настройка базы. Это может занять несколько минут..."
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\scripts\complete-install.ps1" -Action Install -InstallDirectory "$INSTDIR" -SqlMediaPath "$PLUGINSDIR\SqlExpressMedia.exe" -AcceptSqlLicense'
  Pop $PhaseResult
  ${If} $PhaseResult == "3010"
    SetRebootFlag true
  ${ElseIf} $PhaseResult == "3011"
    StrCpy $PreparedThisRun "0"
    SetErrorLevel 3010
    Abort "SQL Server установлен. Перезагрузите Windows и повторно запустите этот же файл, чтобы завершить настройку программы."
  ${ElseIf} $PhaseResult != "0"
    nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\complete-install.ps1" -Action Recover -InstallDirectory "$INSTDIR"'
    Pop $0
    StrCpy $PreparedThisRun "0"
    SetErrorLevel 1
    Abort "Установка не завершена. База и настройки сохранены. Журнал: ProgramData\PackLabelling\Installer. Повторите запуск этого файла."
  ${EndIf}
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "Software\PackLabelling" "InstallDirectory" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "DisplayName" "PackLabelling"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "DisplayIcon" "$INSTDIR\WinForms\PackLabelling.WinForms.exe"
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "NoModify" 1
  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling" "NoRepair" 1
  CreateDirectory "$SMPROGRAMS\PackLabelling"
  SetOutPath "$INSTDIR\WinForms"
  CreateShortcut "$SMPROGRAMS\PackLabelling\PackLabelling.lnk" "$INSTDIR\WinForms\PackLabelling.WinForms.exe"
  CreateShortcut "$DESKTOP\PackLabelling.lnk" "$INSTDIR\WinForms\PackLabelling.WinForms.exe"
  CreateShortcut "$SMPROGRAMS\PackLabelling\Руководство по установке.lnk" "$WINDIR\notepad.exe" '"$INSTDIR\docs\offline-installer.md"'
  SetOutPath "$INSTDIR"
SectionEnd
Function .onInstFailed
  ${If} $PreparedThisRun == "1"
    nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\complete-install.ps1" -Action Recover -InstallDirectory "$INSTDIR"'
    Pop $0
  ${EndIf}
FunctionEnd
Function un.onInit
  !insertmacro AcquireSetupMutex
  SetRegView 64
  SetShellVarContext all
FunctionEnd
Section "Uninstall"
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\scripts\complete-install.ps1" -Action Remove -InstallDirectory "$INSTDIR"'
  Pop $0
  ${If} $0 != "0"
    SetErrorLevel 1
    Abort "Удаление не завершено. Закройте программу и завершите маркировку. База и настройки сохранены."
  ${EndIf}
  Delete "$DESKTOP\PackLabelling.lnk"
  RMDir /r "$SMPROGRAMS\PackLabelling"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PackLabelling"
  DeleteRegKey HKLM "Software\PackLabelling"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
