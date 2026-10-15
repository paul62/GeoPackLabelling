$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$serviceExe = Join-Path $projectRoot 'artifacts/Service/PackLabelling.Service.exe'
$uiExe = Join-Path $projectRoot 'artifacts/WinForms/PackLabelling.WinForms.exe'
if (!(Test-Path $serviceExe) -or !(Test-Path $uiExe)) { throw 'Run build.ps1 first.' }
$config = Get-Content (Join-Path $projectRoot 'artifacts/Service/appsettings.json') -Raw | ConvertFrom-Json
if (!$config.Simulation) { throw 'This script requires Simulation=true.' }
Start-Process -FilePath $serviceExe -WorkingDirectory (Split-Path $serviceExe)
Start-Process -FilePath $uiExe -WorkingDirectory (Split-Path $uiExe)
