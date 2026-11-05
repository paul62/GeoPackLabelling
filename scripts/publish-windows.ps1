param([string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/Windows-x64'),[string]$SourceCommit=$env:GITHUB_SHA)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path $output) { throw 'Choose an empty output directory for a reproducible package.' }
New-Item -ItemType Directory -Path $output | Out-Null
Push-Location $projectRoot
try {
    foreach ($name in @('Service', 'WinForms', 'LabelConvert')) {
        & dotnet publish "src/PackLabelling.$name" -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o (Join-Path $output $name)
        if ($LASTEXITCODE -ne 0) { throw "$name publish failed" }
    }
    & python -B scripts/collect-licenses.py --output (Join-Path $output 'ThirdPartyLicenses')
    if ($LASTEXITCODE -ne 0) { throw 'Unreviewed package licenses block this distribution.' }
    Copy-Item samples/mxl (Join-Path $output 'LabelConvert/Samples') -Recurse
    Copy-Item sql (Join-Path $output 'sql') -Recurse
    Copy-Item docs (Join-Path $output 'docs') -Recurse
    Copy-Item plc (Join-Path $output 'plc') -Recurse
    New-Item -ItemType Directory (Join-Path $output 'design') | Out-Null
    foreach ($file in @('mxl-roll-preview-300.png', 'main-form-plc-style.png', 'main-form-plc-style.svg', 'main-form-plc-style-v5.png', 'main-form-plc-style-v5.svg', 'main-form-plc-style-v6.png', 'main-form-plc-style-v6.svg', 'main-form-plc-style-v7.png', 'main-form-plc-style-v7.svg')) {
        Copy-Item (Join-Path 'design' $file) (Join-Path $output "design/$file")
    }
    New-Item -ItemType Directory (Join-Path $output 'scripts') | Out-Null
    foreach ($file in @('start-demo.ps1', 'install-service.ps1', 'install-sql-express.ps1', 'setup-sql-express.ps1', 'backup-local-db.ps1', 'check-sql-express-setup.ps1', 'setup-local-db.ps1', 'local-config.ps1', 'complete-install.ps1', 'check-connections.ps1')) {
        Copy-Item (Join-Path $PSScriptRoot $file) (Join-Path $output "scripts/$file")
    }
    Copy-Item docs/windows-package.md (Join-Path $output 'README.md')
    Copy-Item docs/bench-deployment.md (Join-Path $output 'START-TEST.md')
    Copy-Item docs/bench-deployment.html (Join-Path $output 'START-TEST.html')
    Copy-Item validation-report.json (Join-Path $output 'validation-report.json')
    Copy-Item scripts/start-demo.cmd (Join-Path $output 'Start-Demo.cmd')
    Copy-Item scripts/setup-local-db.cmd (Join-Path $output 'Setup-Local-Database.cmd')
    Copy-Item scripts/check-connections.cmd (Join-Path $output 'Check-Connections.cmd')
    Copy-Item scripts/check-local-database.cmd (Join-Path $output 'Check-Local-Database.cmd')
    Copy-Item docs/connection-test.md (Join-Path $output 'CONNECT-DB-PLC.md')
    Copy-Item docs/s7-bench.md (Join-Path $output 'START-S7.md')
    Copy-Item docs/standalone-print-test.md (Join-Path $output 'PRINT-TEST.md')
    Copy-Item docs/windows-service-printer-setup.md (Join-Path $output 'WINDOWS-PRINTER-SETUP.md')
    [ordered]@{
        Platform = 'win-x64'; SelfContained = $true; Configuration = 'Release'
        Commit = $SourceCommit; CreatedUtc = [DateTime]::UtcNow.ToString('o')
        WorkflowRun = $env:GITHUB_RUN_ID; Distribution = 'Portable bench package; no installer or SQL media'
    } | ConvertTo-Json | Set-Content (Join-Path $output 'build-info.json') -Encoding utf8
    $manifest = Get-ChildItem $output -File -Recurse | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($output.Length + 1).Replace('\', '/')
        '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $relative
    }
    $manifest | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8
} finally { Pop-Location }



