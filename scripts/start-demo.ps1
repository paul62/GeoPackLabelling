$ErrorActionPreference = 'Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$projectRoot = Split-Path -Parent $PSScriptRoot
$packageRoot = $projectRoot
if (!(Test-Path (Join-Path $packageRoot 'Service/PackLabelling.Service.exe'))) {
    $packageRoot = Join-Path $projectRoot 'artifacts/Windows-x64'
}
$serviceExe = Join-Path $packageRoot 'Service/PackLabelling.Service.exe'
$uiExe = Join-Path $packageRoot 'WinForms/PackLabelling.WinForms.exe'
if (!(Test-Path $serviceExe) -or !(Test-Path $uiExe)) { throw 'Run build.ps1 first.' }
$config = Get-Content (Join-Path $packageRoot 'Service/appsettings.json') -Raw | ConvertFrom-Json
if (!$config.Simulation) { throw 'This script requires Simulation=true.' }
if (Get-Process -Name 'PackLabelling.Service' -ErrorAction SilentlyContinue) { throw 'Stop the running equipment process before starting the demo.' }
Start-Process -FilePath $serviceExe -WorkingDirectory (Split-Path $serviceExe)
Start-Process -FilePath $uiExe -WorkingDirectory (Split-Path $uiExe)
