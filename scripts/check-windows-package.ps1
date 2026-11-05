#requires -Version 5.1
param([string]$PackageDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/Windows-x64'))
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path $PackageDirectory).Path
Get-ChildItem $PSScriptRoot -Filter '*.ps1' | ForEach-Object {
    $tokens = $null; $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$tokens, [ref]$errors)
    if ($errors) { throw "PowerShell syntax error in $($_.Name): $errors" }
}
$service = $null; $ui = $null; $pipe = $null
try {
    foreach ($name in @('Service', 'WinForms', 'LabelConvert')) {
        $folder = Join-Path $package $name
        foreach ($file in @("PackLabelling.$name.exe", 'coreclr.dll', 'hostfxr.dll')) {
            if (!(Test-Path (Join-Path $folder $file))) { throw "Missing self-contained file: $name/$file" }
        }
        $runtime = Get-Content (Join-Path $folder "PackLabelling.$name.runtimeconfig.json") -Raw | ConvertFrom-Json
        if (!$runtime.runtimeOptions.includedFrameworks -or $runtime.runtimeOptions.framework -or $runtime.runtimeOptions.frameworks) { throw "$name requires a shared runtime" }
    }
    foreach ($relative in @('validation-report.json','Setup-Local-Database.cmd','START-TEST.html','START-TEST.md','Service/appsettings.Probe.example.json','scripts/setup-sql-express.ps1','scripts/setup-local-db.ps1','scripts/install-sql-express.ps1','scripts/backup-local-db.ps1','sql/009-mssql-local.sql','sql/010-local-equipment-settings.sql','docs/local-database-setup.md')) {
        if (!(Test-Path (Join-Path $package $relative))) { throw ('Missing Express setup component: ' + $relative) }
    }
    foreach($relative in @('Check-Connections.cmd','Check-Local-Database.cmd','CONNECT-DB-PLC.md','scripts/check-connections.ps1','Service/appsettings.ConnectionCheck.Plc.example.json','Service/appsettings.ConnectionCheck.Udt.example.json','docs/opcua-structured-client.md')) {
        if(!(Test-Path (Join-Path $package $relative))){throw ('Missing connection-test component: '+$relative)}
    }
    $plcFolder = Join-Path $package 'plc/labeller-s71200-v45-v46'
    foreach($relative in @('plc/labeller-s71200-v44/Labeller_S71200_V44.scl','plc/labeller-s71200-v44/README.md','docs/opcua-s71200-v44-step-by-step.md',
        'plc/labeller-s71200-v45-v46/Labeller_S71200_V45_V46.scl','plc/labeller-s71200-v45-v46/README.md',
        'plc/labeller-s71200-v45-v46/CYCLE-AND-WIRING.md','plc/labeller-s71200-v45-v46/opcua-scalar-map.tsv',
        'plc/labeller-s71200-v45-v46/applicator-plc.scalar-v3.example.json','plc/labeller-s71200-v45-v46/opcua-structured-map.tsv',
        'plc/labeller-s71200-v45-v46/applicator-plc.structured-v3.example.json',
        'plc/labeller-s71200-v45-v46/udt-contract.json','plc/labeller-s71200-v45-v46/PackLabelling.Labeller.NodeSet2.xml',
        'plc/labeller-s71200-v45-v46/profiles/fw45.json','plc/labeller-s71200-v45-v46/profiles/fw46.json')) {
        if(!(Test-Path (Join-Path $package $relative))){throw ('Missing PLC firmware component: '+$relative)}
    }
    foreach($version in @('4.5','4.6')) {
        $profile = Get-Content (Join-Path $plcFolder ('profiles/fw'+$version.Replace('.','')+'.json')) -Raw | ConvertFrom-Json
        $sclHash = (Get-FileHash (Join-Path $plcFolder 'Labeller_S71200_V45_V46.scl') -Algorithm SHA256).Hash.ToLowerInvariant()
        if($profile.Firmware -cne $version -or $profile.SclSha256 -cne $sclHash -or $profile.TiaCompiled -or $profile.HardwareTested) {
            throw ('Invalid/unverified PLC engineering profile: '+$version)
        }
    }
    Write-Host 'PASS: PLC FW4.4/FW4.5/FW4.6 sources, engineering profiles and OPC UA instructions included.'
    foreach($relative in @('START-S7.md','PRINT-TEST.md','WINDOWS-PRINTER-SETUP.md','docs/no-cost-components.md','Service/appsettings.ConnectionCheck.S7.example.json',
        'plc/labeller-s7/Labeller_S7_V44_V45_V46.scl','plc/labeller-s7/FB_Line_S7.scl','plc/labeller-s7/s7-contract.json','plc/labeller-s7/s7-offsets.tsv','ThirdPartyLicenses/inventory.json')) {
        if(!(Test-Path (Join-Path $package $relative))){throw ('Missing S7/print/license component: '+$relative)}
    }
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
    if (!$config.Simulation) { throw 'Package must default to simulation.' }
    $service = Start-Process (Join-Path $package 'Service/PackLabelling.Service.exe') -WorkingDirectory (Join-Path $package 'Service') -PassThru
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $config.PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $pipe.Connect(30000)
    $id = [guid]::NewGuid().ToString()
    $bytes = [Text.Encoding]::UTF8.GetBytes((@{id=$id;kind='Snapshot'} | ConvertTo-Json -Compress))
    $prefix = [BitConverter]::GetBytes([int]$bytes.Length)
    $pipe.Write($prefix,0,4); $pipe.Write($bytes,0,$bytes.Length); $pipe.Flush()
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
    Write-Host 'PASS: service-scoped Windows printer catalog IPC and mixed Windows dropdown/TCP address settings at two resolutions.'
    Write-Host 'PASS: published converter, frozen MXL PNG fetched over IPC, responsive WinForms and proportional previews/equal marker geometry at two resolutions.' 
} finally {
    if ($pipe) { $pipe.Dispose() }
    if ($ui -and !$ui.HasExited) { [void]$ui.CloseMainWindow(); if (!$ui.WaitForExit(5000)) { $ui.Kill() } }
    if ($service -and !$service.HasExited) { $service.Kill(); $service.WaitForExit() }
}


