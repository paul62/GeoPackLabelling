#requires -Version 5.1
param([string]$PackageDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/Windows-x64'))
$ErrorActionPreference = 'Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$package = (Resolve-Path $PackageDirectory).Path
Get-ChildItem $PSScriptRoot -Filter '*.ps1' | ForEach-Object {
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$tokens, [ref]$errors)
    if ($errors) { throw "PowerShell syntax error in $($_.Name): $errors" }
}
$service = $null; $ui = $null; $pipe = $null
function Read-PipeBytes([int]$Count) {
    $buffer = New-Object byte[] $Count
    $offset = 0
    while ($offset -lt $Count) {
        $task = $pipe.ReadAsync($buffer,$offset,$Count-$offset)
        if (!$task.Wait(10000)) { throw 'IPC read timed out.' }
        $read = $task.Result
        if ($read -eq 0) { throw 'IPC ended before complete reply.' }
        $offset += $read
    }
    return ,$buffer
}
try {
    foreach ($name in @('Service', 'WinForms', 'LabelConvert')) {
        $folder = Join-Path $package $name
        foreach ($file in @("PackLabelling.$name.exe", 'coreclr.dll', 'hostfxr.dll')) {
            if (!(Test-Path (Join-Path $folder $file))) { throw "Missing self-contained file: $name/$file" }
        }
        $runtime = Get-Content (Join-Path $folder "PackLabelling.$name.runtimeconfig.json") -Raw | ConvertFrom-Json
        if (!$runtime.runtimeOptions.includedFrameworks -or $runtime.runtimeOptions.framework -or $runtime.runtimeOptions.frameworks) { throw "$name requires a shared runtime" }
    }
    $saver=Join-Path $package 'WinForms/PackLabelling.scr'
    if((Get-FileHash -LiteralPath $saver).Hash -cne (Get-FileHash -LiteralPath (Join-Path $package 'WinForms/PackLabelling.WinForms.exe')).Hash) {
        throw 'The Windows screen saver does not match the published app host.'
    }
    & (Join-Path $PSScriptRoot 'check-screensaver.ps1') -ScreenSaverPath $saver
    foreach($relative in @('Setup-Local-Database.cmd','Update-Local-Database.cmd','Install-Service.cmd','scripts/install-service.ps1','scripts/update-local-db.ps1','Start-PackLabelling.cmd','START-S7.md','PRINT-TEST.md','WINDOWS-PRINTER-SETUP.md','WINDOWS-STARTUP.md',
        'Configure-Label-Printers.cmd','Transfer-Print-Queues.cmd','LABEL-PRINTER-SETUP.md','Collect-Service-Diagnostics.cmd','SERVICE-DIAGNOSTICS.md','scripts/collect-service-diagnostics.ps1','scripts/setup-local-db.ps1','scripts/setup-sql-express.ps1','sql/009-mssql-local.sql','sql/010-local-equipment-settings.sql',
        'Service/appsettings.ConnectionCheck.S7.example.json','Service/appsettings.Production.example.json',
        'plc/labeller-s7/01_Types.scl','plc/labeller-s7/02_FB_LABELLER.scl','plc/labeller-s7/DB_Interface.scl','plc/labeller-s7/ApplicatorExample.scl',
        'plc/labeller-s7/winder/FB_WinderExchange.scl','plc/labeller-s7/palletizer/FB_PalletizerExchange.scl','plc/labeller-s7/s7-contract.json','plc/labeller-s7/s7-offsets.tsv','ThirdPartyLicenses/inventory.json')) {
        if(!(Test-Path (Join-Path $package $relative))){throw ('Missing release component: '+$relative)}
    }
    if(Test-Path (Join-Path $package 'plc/labeller-s7/Labeller_S7_V44_V45_V46.scl')){throw 'Duplicate aggregate PLC source found in deployment.'}
    if(Test-Path (Join-Path $package 'plc/labeller-s7/Positioner.scl')){throw 'Unrelated positioner program found in the PLC deployment directory.'}
    if(Test-Path (Join-Path $package 'plc/labeller-s7/source')){throw 'Duplicate developer PLC sources found in deployment.'}
    if(Get-ChildItem $package -Recurse -File | Where-Object {$_.Name -match 'Opc[.]Ua|OPCFoundation|^OpcUa|opcua-|NodeSet2'}){throw 'Unused PLC protocol found in release.'}
    $licenses=Get-Content (Join-Path $package 'ThirdPartyLicenses/inventory.json') -Raw | ConvertFrom-Json
    if(!$licenses.Accepted -or @($licenses.Packages|Where-Object Package -Like 'OPCFoundation*').Count){throw 'Unexpected PLC SDK dependency.'}
    $fontSources=Get-Content (Join-Path $package 'Fonts/sources.json') -Raw | ConvertFrom-Json
    foreach($font in $fontSources) {
        $fontPath=Join-Path $package ('Fonts/'+$font.path)
        if(!(Test-Path -LiteralPath $fontPath) -or (Get-FileHash -LiteralPath $fontPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $font.sha256){throw ('Missing or changed bundled font/license: '+$font.path)}
    }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $package 'scripts/install-label-fonts.ps1') -SourceDirectory (Join-Path $package 'Fonts')
    if($LASTEXITCODE -ne 0){throw 'Bundled font installation failed.'}
    Write-Host 'PASS: pinned condensed fonts and OFL licenses verified and installed for the Windows service account.'
    Write-Host 'PASS: S7-only release includes current PLC sources, instructions and reviewed dependencies.'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-local-config.ps1') -ConfigScriptPath (Join-Path $package 'scripts/local-config.ps1')
    if($LASTEXITCODE -ne 0){throw 'Published protected configuration writer failed.'}
    & (Join-Path $PSScriptRoot 'check-console-encoding.ps1') -PackageDirectory $package
    & (Join-Path $PSScriptRoot 'check-standalone-print.ps1') -PackageDirectory $package
    $connectionReport=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-connection-'+[guid]::NewGuid().ToString('N')+'.json')
    $sourceHash=(Get-FileHash (Join-Path $package 'Service/appsettings.json') -Algorithm SHA256).Hash
    try {
        & (Join-Path $package 'Service/PackLabelling.Service.exe') --check-connections --config (Join-Path $package 'Service/appsettings.json') --skip-plc --skip-remote --connection-report $connectionReport
        if($LASTEXITCODE -ne 1){throw 'Connection check must fail with an unconfigured local SQL, not start the host.'}
        $connection=Get-Content -LiteralPath $connectionReport -Raw | ConvertFrom-Json
        if($connection.Passed -or !$connection.ReadOnly -or $connection.CommandsWritten -ne 0 -or $connection.PrinterJobsSent -ne 0 -or !$connection.ProductionSettingsUnchanged){throw 'Invalid read-only diagnostic receipt.'}
        if(@($connection.Checks | Where-Object {$_.Component -eq 'LOCAL_SQL' -and !$_.Passed}).Count -ne 1){throw 'Local SQL failure was not reported.'}
        if((Get-FileHash (Join-Path $package 'Service/appsettings.json') -Algorithm SHA256).Hash -cne $sourceHash){throw 'Diagnostics changed production configuration.'}
        Write-Host 'PASS: published connection-check EXE reports missing local SQL and never enters the equipment host.'
    } finally {if(Test-Path -LiteralPath $connectionReport){Remove-Item -LiteralPath $connectionReport}}
    $converter = Join-Path $package 'LabelConvert/PackLabelling.LabelConvert.exe'
    & $converter --help
    if ($LASTEXITCODE -ne 0) { throw 'Published converter help failed.' }
    $samples = Join-Path $package 'LabelConvert/Samples'
    $output = Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-' + [guid]::NewGuid())
    & $converter convert --input "$samples/roll-qr.mxl" --profile "$samples/roll-qr.profile.json" --data "$samples/roll-qr.demo-data.json" --dpi 300 --language Fingerprint --allow-font-substitution --out $output
    if ($LASTEXITCODE -ne 0) { throw 'Published converter render failed.' }
    foreach ($extension in @('.png','.prn','.report.json')) {
        if ((Get-Item ($output + $extension)).Length -lt 10) { throw "Empty converter output: $extension" }
        Remove-Item ($output + $extension)
    }
    $config = Get-Content (Join-Path $package 'Service/appsettings.json') -Raw | ConvertFrom-Json
    if ($config.Simulation -or (Test-Path (Join-Path $package 'Start-Demo.cmd'))) { throw 'Production package must use real SQL without a test launcher.' }
    & (Join-Path $PSScriptRoot 'check-production-startup.ps1') -PackageDirectory $package
    $fixtureRoot=Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/FixtureHost'
    & dotnet publish (Join-Path (Split-Path -Parent $PSScriptRoot) 'tests/PackLabelling.FixtureHost') -c Release -r win-x64 --self-contained true -o $fixtureRoot
    if($LASTEXITCODE -ne 0){throw 'CI fixture host build failed.'}
    & (Join-Path $PSScriptRoot 'check-service-diagnostics.ps1') -PackageDirectory $package -FixtureDirectory $fixtureRoot
    & (Join-Path $fixtureRoot 'PackLabelling.FixtureHost.exe') --check-admin-settings
    if($LASTEXITCODE -ne 0){throw 'Administrator/registry/pipe checks failed.'}
    $service = Start-Process (Join-Path $fixtureRoot 'PackLabelling.FixtureHost.exe') -ArgumentList ('"'+(Join-Path $package 'Service')+'"') -WorkingDirectory (Join-Path $package 'Service') -PassThru
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $config.PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous, [Security.Principal.TokenImpersonationLevel]::Identification)
    $pipe.Connect(30000)
    $id = [guid]::NewGuid().ToString()
    $bytes = [Text.Encoding]::UTF8.GetBytes((@{id=$id;kind='Snapshot'} | ConvertTo-Json -Compress))
    $prefix = [BitConverter]::GetBytes([int]$bytes.Length)
    $pipe.Write($prefix,0,4); $pipe.Write($bytes,0,$bytes.Length); $pipe.Flush()
    $length = [BitConverter]::ToInt32((Read-PipeBytes 4),0)
    if ($length -lt 1 -or $length -gt 8388608) { throw 'Invalid IPC frame.' }
    $reply = [Text.Encoding]::UTF8.GetString((Read-PipeBytes $length)) | ConvertFrom-Json
    if ($reply.id -ne $id -or !$reply.accepted -or !$reply.snapshot.simulation -or $reply.snapshot.markers.Count -ne 3) { throw 'Invalid service snapshot.' }
    function Invoke-DemoRequest($Request) {
        $Request.id = [guid]::NewGuid().ToString()
        $data = [Text.Encoding]::UTF8.GetBytes(($Request | ConvertTo-Json -Depth 12 -Compress))
        $head = [BitConverter]::GetBytes([int]$data.Length)
        $pipe.Write($head,0,4); $pipe.Write($data,0,$data.Length); $pipe.Flush()
        $count = [BitConverter]::ToInt32((Read-PipeBytes 4),0)
        if ($count -lt 1 -or $count -gt 8388608) { throw 'Invalid preview IPC frame.' }
        $answer = [Text.Encoding]::UTF8.GetString((Read-PipeBytes $count)) | ConvertFrom-Json
        if ($answer.id -ne $Request.id) { throw 'Preview correlation mismatch.' }
        return $answer
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $reply = Invoke-DemoRequest @{kind='Snapshot'}
        if ($reply.snapshot.databaseConnected -and !($reply.snapshot.plcs | Where-Object { !$_.canCommand })) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    $network = Invoke-DemoRequest @{kind='GetEquipmentSettings'}
    if (!$network.accepted -or !$network.equipmentSettings -or $network.equipmentSettings.values.devices.Count -ne 8 -or $network.equipmentSettings.canSave) {
        throw 'Published equipment settings IPC must expose 5 PLCs and 3 printers without pretending to persist when local SQL is not configured.'
    }
    $deniedSave = Invoke-DemoRequest @{kind='SaveEquipmentSettings';equipmentSettings=@{lineNumber=7;devices=@()};expectedSettingsRevision=0}
    if ($deniedSave.accepted -or $deniedSave.snapshot.configuration.restartRequired) { throw 'A demo without local SQL accepted settings persistence or incorrectly blocked existing demo connections.' }
    $catalog=Invoke-DemoRequest @{kind='ListWindowsPrinters'}
    if($catalog.accepted) {
        if(!$catalog.windowsPrinters -or !$catalog.windowsPrinters.account -or $null -eq $catalog.windowsPrinters.names){throw 'Invalid service printer catalog IPC.'}
    } elseif(!$catalog.message){throw 'Spooler enumeration failed without an actionable message.'}
    $print = Invoke-DemoRequest @{kind='Print';marker='Roll'}
    if (!$print.accepted) { throw ('Demo print rejected: ' + $print.message) }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $reply = Invoke-DemoRequest @{kind='Snapshot'}
        $preview = $reply.snapshot.previews | Where-Object { $_.marker -eq 'Roll' }
        if ($preview) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$preview) { throw 'Prepared MXL preview did not appear.' }
    $frame = Invoke-DemoRequest @{kind='Preview';jobId=$preview.jobId}
    if (!$frame.accepted -or !$frame.preview.png -or $frame.preview.info.jobId -ne $preview.jobId) { throw 'Saved preview unavailable over IPC.' }
    $png = [Convert]::FromBase64String($frame.preview.png)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($png)).Replace('-','') } finally { $sha.Dispose() }
    if ($hash -ne $preview.pngSha256 -or $preview.width -ne 1181 -or $preview.height -ne 886) { throw 'Preview hash or dimensions differ.' }
    New-Item -ItemType Directory -Force artifacts/Labels | Out-Null
    [IO.File]::WriteAllBytes((Join-Path (Get-Location) 'artifacts/Labels/service-prepared-roll.png'),$png)
    $ui = Start-Process (Join-Path $package 'WinForms/PackLabelling.WinForms.exe') -WorkingDirectory (Join-Path $package 'WinForms') -PassThru
    if (!$ui.WaitForInputIdle(30000)) { throw 'WinForms did not reach the message loop.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $ui.Refresh()
        if ($ui.HasExited) { throw "WinForms exited: $($ui.ExitCode)" }
        if ($ui.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($ui.MainWindowHandle -eq [IntPtr]::Zero -or !$ui.Responding) { throw 'WinForms main window is not responding.' }
    if ($service.HasExited) { throw 'Equipment service exited during GUI startup.' }
    [void]$ui.CloseMainWindow()
    if (!$ui.WaitForExit(5000)) { $ui.Kill(); throw 'WinForms did not close.' }
    $screenshot = Join-Path (Get-Location) 'artifacts/Labels/main-form-release.png'
    $ui = Start-Process (Join-Path $package 'WinForms/PackLabelling.WinForms.exe') -ArgumentList @('--check-layout',('"'+$screenshot+'"')) -WorkingDirectory (Join-Path $package 'WinForms') -PassThru
    if (!$ui.WaitForExit(30000)) { throw 'WinForms layout check timed out.' }
    if ($ui.ExitCode -ne 0 -or !(Test-Path ($screenshot+'.json')) -or !(Test-Path $screenshot)) {
        if (Test-Path ($screenshot+'.error.txt')) { Get-Content ($screenshot+'.error.txt') | Write-Host }
        throw 'WinForms layout or screenshot check failed.'
    }
    Add-Type -AssemblyName System.Drawing
    $image=[Drawing.Image]::FromFile($screenshot)
    try { if($image.Width -ne 1920 -or $image.Height -ne 1000) { throw 'Actual form screenshot is cropped or has the wrong resolution.' } } finally { $image.Dispose() }
    $dropdownShot=Join-Path (Get-Location) 'artifacts/Labels/form-demo-printer-dropdown.png'
    $ui=Start-Process (Join-Path $package 'WinForms/PackLabelling.WinForms.exe') -ArgumentList @('--form-demo','--check-layout',('"'+$dropdownShot+'"')) -WorkingDirectory (Join-Path $package 'WinForms') -PassThru
    if(!$ui.WaitForExit(45000)){throw 'Printer dropdown form check timed out.'}
    if($ui.ExitCode -ne 0 -or !(Test-Path ($dropdownShot+'.json'))) {
        if(Test-Path ($dropdownShot+'.error.txt')){Get-Content ($dropdownShot+'.error.txt')|Write-Host}
        throw 'Windows printer dropdown / mixed TCP settings layout failed.'
    }
    $offlineShot=Join-Path (Get-Location) 'artifacts/Labels/offline-settings.png'
    $offlineUi=Start-Process (Join-Path $package 'WinForms/PackLabelling.WinForms.exe') -ArgumentList @('--pipe',('PackLabelling.NoService.'+[guid]::NewGuid().ToString('N')),'--open-settings','--check-offline-settings','--check-layout',('"'+$offlineShot+'"')) -WorkingDirectory (Join-Path $package 'WinForms') -PassThru
    if(!$offlineUi.WaitForExit(30000)){$offlineUi.Kill();throw 'Offline settings check timed out.'}
    if($offlineUi.ExitCode -ne 0){if(Test-Path ($offlineShot+'.error.txt')){Get-Content ($offlineShot+'.error.txt')};throw 'Offline administrator settings/password editor checks failed.'}
    Write-Host 'PASS: first-start administrator settings without LocalConfig/SQL/service and masked password round trip at two resolutions.'
    Write-Host 'PASS: service-scoped Windows printer catalog IPC and mixed Windows dropdown/TCP address settings at two resolutions.'
    Write-Host 'PASS: published converter, frozen MXL PNG fetched over IPC, responsive WinForms and proportional previews/equal marker geometry at two resolutions.' 
    Write-Host 'PASS: local/ERP preview picker, filled raster, frozen Windows print drawing and non-overlapping article/batch/preview/settings/service controls.'
} finally {
    if ($pipe) { $pipe.Dispose() }
    if ($ui -and !$ui.HasExited) { [void]$ui.CloseMainWindow(); if (!$ui.WaitForExit(5000)) { $ui.Kill() } }
    if ($service -and !$service.HasExited) { $service.Kill(); $service.WaitForExit() }
}


