param([string]$OutputDirectory='artifacts/FormTest')
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path $output){throw 'Choose a new output directory.'}
& dotnet publish src/PackLabelling.WinForms -c Release -r win-x64 --self-contained true -p:FormTestOnly=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false -p:DebugType=None -o $output
if($LASTEXITCODE -ne 0){throw 'Form-only publish failed.'}
Copy-Item docs/form-test.md (Join-Path $output 'README.md')
@'
@echo off
start "" "%~dp0PackLabelling.WinForms.exe"
'@ | Set-Content (Join-Path $output 'Start-Form-Test.cmd') -Encoding ascii
[ordered]@{Commit=$env:GITHUB_SHA;Platform='win-x64';SelfContained=$true;SingleFile=$true;FormTestOnly=$true;ExternalServices=$false;PersistentStorage=$false;WorkflowRun=$env:GITHUB_RUN_ID} | ConvertTo-Json | Set-Content (Join-Path $output 'form-test-build.json') -Encoding utf8
if(!(Test-Path (Join-Path $output 'PackLabelling.WinForms.exe'))){throw 'Form EXE is missing.'}
if(Get-ChildItem $output -File -Recurse | Where-Object {$_.Name -match 'PackLabelling.Service|SqlClient|Opc.Ua|Npgsql|appsettings'}){throw 'The form-only package contains an equipment component.'}
Write-Host 'Published form-only self-contained EXE. No service or database configuration included.'
