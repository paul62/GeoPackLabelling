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
    & (Join-Path $PSScriptRoot 'publish-windows.ps1')
} finally { Pop-Location }
