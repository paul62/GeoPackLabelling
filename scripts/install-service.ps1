param(
    [string]$ExecutablePath = '',
    [string]$ConfigName = 'LocalConfig\appsettings.Local.json',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$SqlInstanceName = 'PACKLABELLING'
)
$ErrorActionPreference = 'Stop'
if (!$ExecutablePath) {
    $root = Split-Path -Parent $PSScriptRoot
    $ExecutablePath = Join-Path $root 'Service/PackLabelling.Service.exe'
    if (!(Test-Path $ExecutablePath)) { $ExecutablePath = Join-Path $root 'artifacts/Windows-x64/Service/PackLabelling.Service.exe' }
}
$serviceName = 'PackLabelling.Equipment'
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) { throw 'Service exists. This script will not replace it.' }
$exe = (Resolve-Path $ExecutablePath).Path
if ($exe.Contains('"') -or $ConfigName.Contains('"')) { throw 'Invalid path/config name.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run as administrator.' }
if (!(Test-Path (Join-Path (Split-Path -Parent $exe) $ConfigName))) { throw 'Run Setup-Local-Database.cmd and configure the protected LocalConfig file before installing the service.' }
$sqlService='MSSQL$'+$SqlInstanceName
if (!(Get-Service -Name $sqlService -ErrorAction SilentlyContinue)) { throw 'Install the dedicated SQL Express instance first, or pass its -SqlInstanceName.' }
$binaryPath = '"' + $exe + '" --config "' + $ConfigName + '"'
& sc.exe create $serviceName binPath= $binaryPath start= auto DisplayName= 'PackLabelling Equipment'
if ($LASTEXITCODE -ne 0) { throw 'Service creation failed.' }
& sc.exe config $serviceName depend= $sqlService
if ($LASTEXITCODE -ne 0) { throw 'SQL service dependency configuration failed.' }
& sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/15000/restart/60000
if ($LASTEXITCODE -ne 0) { throw 'Recovery configuration failed.' }
Write-Host 'Service created. Start it when configuration is ready.'
