param([string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/Windows-x64'),[string]$SourceCommit=$env:GITHUB_SHA)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $projectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$release = Get-Content (Join-Path $projectRoot 'release.json') -Raw | ConvertFrom-Json
if ($release.tag -cne ('v'+$version)) { throw 'Release tag and application version do not match.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path $output) { throw 'Choose an empty output directory for a reproducible package.' }
New-Item -ItemType Directory -Path $output | Out-Null
Push-Location $projectRoot
try {
    & python -B scripts/stage-label-fonts.py
    if ($LASTEXITCODE -ne 0) { throw 'Verified label fonts could not be staged.' }
    foreach ($name in @('Service', 'WinForms', 'LabelConvert')) {
        & dotnet publish "src/PackLabelling.$name" -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishSingleFile=false -o (Join-Path $output $name)
        if ($LASTEXITCODE -ne 0) { throw "$name publish failed" }
    }
    Copy-Item (Join-Path $output 'WinForms/PackLabelling.WinForms.exe') (Join-Path $output 'WinForms/PackLabelling.scr')
    & python -B scripts/collect-licenses.py --output (Join-Path $output 'ThirdPartyLicenses')
    if ($LASTEXITCODE -ne 0) { throw 'Unreviewed package licenses block this distribution.' }
    Copy-Item samples/mxl (Join-Path $output 'LabelConvert/Samples') -Recurse
    Copy-Item sql (Join-Path $output 'sql') -Recurse
    Copy-Item assets/fonts/files (Join-Path $output 'Fonts') -Recurse
    Copy-Item assets/fonts/sources.json (Join-Path $output 'Fonts/sources.json')
    Copy-Item docs/label-fonts.md (Join-Path $output 'Fonts/README.md')
    Copy-Item scripts/install-label-fonts.cmd (Join-Path $output 'Install-Label-Fonts.cmd')
    Copy-Item scripts/install-arial-narrow.cmd (Join-Path $output 'Install-Arial-Narrow.cmd')
    New-Item -ItemType Directory (Join-Path $output 'docs') | Out-Null
    foreach($doc in @('s7-bench.md','standalone-print-test.md','windows-service-printer-setup.md','no-cost-components.md','local-database-setup.md','erp-articles-offline.md','database-offline-sync.md','mxl-pm43.md','windows-startup.md','release-v0.3.0.md','release-v0.3.1.md','release-v0.3.2.md','release-v0.3.3.md','release-v0.3.4.md','release-v0.3.5.md','release-v0.3.6.md','release-v0.3.7.md','release-v0.3.8.md','release-v0.3.9.md','release-v0.3.10.md','release-v0.3.11.md','release-v0.3.12.md','release-v0.3.13.md','release-v0.3.14.md','release-v0.3.15.md','release-v0.3.16.md','release-v0.3.17.md','release-v0.3.18.md','release-v0.3.19.md','release-v0.3.20.md','release-v0.3.21.md','release-v0.3.22.md','release-v0.3.23.md','release-v0.3.24.md','release-v0.3.25.md','release-v0.3.26.md','release-v0.3.27.md','release-v0.3.28.md','release-v0.3.29.md','release-v0.3.30.md','release-v0.3.31.md','release-v0.3.32.md','release-v0.3.33.md','release-v0.3.34.md','release-v0.3.35.md','release-v0.3.36.md','release-v0.3.37.md','release-v0.3.38.md','release-v0.3.39.md','release-v0.3.40.md','release-v0.3.41.md','release-v0.3.42.md','release-v0.3.43.md','release-v0.3.44.md','release-v0.3.45.md','release-v0.3.46.md','label-printer-setup.md','service-diagnostics.md','batch-and-shifts.md','device-availability.md','label-fonts.md','logistics-code.md','packaging-mxl.md','preview-field-bindings.md','administrator-settings.md','marking-controls.md','pc-watchdog-and-operator-tools.md')) {
        Copy-Item (Join-Path 'docs' $doc) (Join-Path $output ('docs/'+$doc))
    }
    $plcOutput=Join-Path $output 'plc/labeller-s7'
    New-Item -ItemType Directory -Path $plcOutput -Force | Out-Null
    foreach($plcFile in @('s7-contract.json','s7-offsets.tsv','README.md','CYCLE-AND-WIRING.md')) {
        Copy-Item (Join-Path 'plc/labeller-s7' $plcFile) (Join-Path $plcOutput $plcFile)
    }
    foreach($line in @('winder','palletizer')) {
        Copy-Item (Join-Path 'plc/labeller-s7' $line) $plcOutput -Recurse
    }
    New-Item -ItemType Directory (Join-Path $output 'scripts') | Out-Null
    Copy-Item scripts/install-label-fonts.ps1 (Join-Path $output 'scripts/install-label-fonts.ps1')
    foreach ($file in @('install-service.ps1', 'install-sql-express.ps1', 'setup-sql-express.ps1', 'backup-local-db.ps1', 'update-local-db.ps1', 'check-sql-express-setup.ps1', 'setup-local-db.ps1', 'local-config.ps1', 'complete-install.ps1', 'check-connections.ps1','collect-service-diagnostics.ps1')) {
        Copy-Item (Join-Path $PSScriptRoot $file) (Join-Path $output "scripts/$file")
    }
    Copy-Item 'plc/labeller-s7/source/01_Types.scl' (Join-Path $plcOutput '01_Types.scl')
    Copy-Item 'plc/labeller-s7/source/02_FB_LABELLER.scl' (Join-Path $plcOutput '02_FB_LABELLER.scl')
    $interface=Get-Content 'plc/labeller-s7/source/03_Interface.scl' -Raw
    $boundary=$interface.IndexOf('DATA_BLOCK "DB_LABELLER_INSTANCE"')
    if($boundary -lt 0){throw 'PLC applicator example is missing.'}
    [IO.File]::WriteAllText((Join-Path $plcOutput 'DB_Interface.scl'),$interface.Substring(0,$boundary),[Text.UTF8Encoding]::new($true))
    [IO.File]::WriteAllText((Join-Path $plcOutput 'ApplicatorExample.scl'),$interface.Substring($boundary),[Text.UTF8Encoding]::new($true))
    Copy-Item README.md (Join-Path $output 'README.md')
    Copy-Item docs/s7-bench.md (Join-Path $output 'START-S7.md')
    Copy-Item docs/pc-watchdog-and-operator-tools.md (Join-Path $output 'PC-WATCHDOG-AND-TOOLS.md')
    Copy-Item docs/marking-controls.md (Join-Path $output 'MARKING-CONTROLS.md')
    Copy-Item docs/administrator-settings.md (Join-Path $output 'ADMINISTRATOR-SETTINGS.md')
    Copy-Item docs/packaging-mxl.md (Join-Path $output 'PACKAGING-MXL.md')
    Copy-Item docs/batch-and-shifts.md (Join-Path $output 'BATCH-AND-SHIFTS.md')
    Copy-Item docs/device-availability.md (Join-Path $output 'DEVICE-AVAILABILITY.md')
    Copy-Item docs/label-fonts.md (Join-Path $output 'LABEL-FONTS.md')
    Copy-Item docs/logistics-code.md (Join-Path $output 'LOGISTICS-CODE.md')
    New-Item -ItemType Directory -Path (Join-Path $output 'Service/Templates/Packaging') -Force | Out-Null
    Copy-Item samples/mxl/packaging-pallet.profile.json (Join-Path $output 'Service/Templates/Packaging/packaging-pallet.profile.json')
    Copy-Item docs/s7-bench.md (Join-Path $output 'START-TEST.md')
    Copy-Item docs/standalone-print-test.md (Join-Path $output 'PRINT-TEST.md')
    Copy-Item docs/windows-service-printer-setup.md (Join-Path $output 'WINDOWS-PRINTER-SETUP.md')
    Copy-Item docs/windows-startup.md (Join-Path $output 'WINDOWS-STARTUP.md')
    Copy-Item scripts/configure-label-printers.cmd (Join-Path $output 'Configure-Label-Printers.cmd')
    Copy-Item scripts/transfer-print-queues.cmd (Join-Path $output 'Transfer-Print-Queues.cmd')
    Copy-Item docs/label-printer-setup.md (Join-Path $output 'LABEL-PRINTER-SETUP.md')
    Copy-Item scripts/collect-service-diagnostics.cmd (Join-Path $output 'Collect-Service-Diagnostics.cmd')
    Copy-Item docs/service-diagnostics.md (Join-Path $output 'SERVICE-DIAGNOSTICS.md')
    Copy-Item scripts/start-application.cmd (Join-Path $output 'Start-PackLabelling.cmd')
    Copy-Item scripts/start-application.ps1 (Join-Path $output 'scripts/start-application.ps1')
    Copy-Item scripts/setup-local-db.cmd (Join-Path $output 'Setup-Local-Database.cmd')
    Copy-Item scripts/install-service.cmd (Join-Path $output 'Install-Service.cmd')
    Copy-Item scripts/update-local-db.cmd (Join-Path $output 'Update-Local-Database.cmd')
    Copy-Item scripts/check-connections.cmd (Join-Path $output 'Check-Connections.cmd')
    Copy-Item scripts/check-local-database.cmd (Join-Path $output 'Check-Local-Database.cmd')
    [ordered]@{
        Platform = 'win-x64'; SelfContained = $true; Configuration = 'Release'
        Commit = $SourceCommit; CreatedUtc = [DateTime]::UtcNow.ToString('o')
        WorkflowRun = $env:GITHUB_RUN_ID; Version = $version; VisualMxlBindings = $true; VisualBindingEditorV2 = $true; ConfigurableQrMargin = $true; ConfigurableApplicatorOrder = $false; InterfaceTheme = "BlueLight"; SharedMxlDataProfiles = $true; ErpQrProtection = $true; PreviewPrintDriverMedia = $true; ScrollableServiceOutputs = $true
        Distribution = "PackLabelling v$version; real SQL; S7 layout 2; PC watchdog; visual MXL bindings; no installer or SQL media"
        PlcNativeLayout = 2; PcWatchdog = $true; ManualArticles = $true; LocalFilePreview = $true; CheckboxOnlyControl = $true; AdministratorSettings = $true; RegistryConfiguration = $true; PackagingMxl = $true; QrLength = 27; CatalogSelection = $false; LogisticsCode = $true; LogisticsLength = 48; LogisticsQuantityRule = 'Truncate'; ContinuousDeviceAvailability = $true; MxlEmptyLocalizedText = $true; MxlBackgroundFirst = $true; CondensedFonts = $true; ShiftBatchConfirmation = $true; FrozenArticleSnapshot = $true; DisabledMarkerBypass = $true
    } | ConvertTo-Json | Set-Content (Join-Path $output 'build-info.json') -Encoding utf8
    $manifest = Get-ChildItem $output -File -Recurse | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($output.Length + 1).Replace('\', '/')
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $relative
    }
    $manifest | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8
} finally { Pop-Location }



