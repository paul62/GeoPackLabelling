$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    & dotnet restore PackLabelling.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
    & dotnet build PackLabelling.slnx -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet run --project tests/PackLabelling.Checks -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Checks failed' }
    & dotnet publish src/PackLabelling.Service -c Release -r win-x64 --self-contained false -o artifacts/Service
    if ($LASTEXITCODE -ne 0) { throw 'Service publish failed' }
    & dotnet publish src/PackLabelling.WinForms -c Release -r win-x64 --self-contained false -o artifacts/WinForms
    if ($LASTEXITCODE -ne 0) { throw 'WinForms publish failed' }
    & dotnet publish src/PackLabelling.LabelConvert -c Release -r win-x64 --self-contained false -o artifacts/LabelConvert
    if ($LASTEXITCODE -ne 0) { throw 'Label converter publish failed' }
} finally { Pop-Location }
