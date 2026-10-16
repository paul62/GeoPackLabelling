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
    if ($length -lt 1 -or $length -gt 524288) { throw 'Invalid IPC frame.' }
    $reply = [Text.Encoding]::UTF8.GetString((Read-PipeBytes $length)) | ConvertFrom-Json
    if ($reply.id -ne $id -or !$reply.accepted -or !$reply.snapshot.simulation -or $reply.snapshot.markers.Count -ne 3) { throw 'Invalid service snapshot.' }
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
    Write-Host 'PASS: published self-contained converter, MXL render, service IPC snapshot, three markers and responsive WinForms window.'
} finally {
    if ($pipe) { $pipe.Dispose() }
    if ($ui -and !$ui.HasExited) { [void]$ui.CloseMainWindow(); if (!$ui.WaitForExit(5000)) { $ui.Kill() } }
    if ($service -and !$service.HasExited) { $service.Kill(); $service.WaitForExit() }
}
