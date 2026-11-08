#requires -Version 5.1
$ErrorActionPreference='Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$root=Split-Path -Parent $PSScriptRoot
$serviceExe=Join-Path $root 'Service/PackLabelling.Service.exe'
$uiExe=Join-Path $root 'WinForms/PackLabelling.WinForms.exe'
$config=Join-Path $root 'Service/LocalConfig/appsettings.Local.json'
if(!(Test-Path -LiteralPath $serviceExe)-or !(Test-Path -LiteralPath $uiExe)){throw 'Unpack the complete release ZIP.'}
$service=Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue
if($service) {
    if($service.Status -ne 'Running'){throw 'Start the installed PackLabelling.Equipment service in services.msc.'}
} elseif(!(Get-Process -Name 'PackLabelling.Service' -ErrorAction SilentlyContinue)) {
    if(!(Test-Path -LiteralPath $config)){throw 'Use the existing Service/LocalConfig configuration or run Setup-Local-Database.cmd for a new station.'}
    Start-Process -FilePath $serviceExe -ArgumentList @('--config',('"'+$config+'"')) -WorkingDirectory (Split-Path $serviceExe)
}
Start-Process -FilePath $uiExe -WorkingDirectory (Split-Path $uiExe)
