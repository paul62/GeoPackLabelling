#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$PackageDirectory)
$ErrorActionPreference='Stop'
$package=(Resolve-Path $PackageDirectory).Path
$exe=Join-Path $package 'Service/PackLabelling.Service.exe'
$directory=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-printbench-'+[guid]::NewGuid().ToString('N'))
$listener=$null;$client=$null
New-Item -ItemType Directory $directory|Out-Null
try {
    $inputFile=Join-Path $directory 'binary.prn'
    [byte[]]$original=@(0,255,13,10,128,0,65,66,67,26)
    [IO.File]::WriteAllBytes($inputFile,$original)
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$listener.Start()
    $port=([Net.IPEndPoint]$listener.LocalEndpoint).Port
    $accept=$listener.AcceptTcpClientAsync()
    $raw=Join-Path $directory 'raw'
    & $exe --print-test --prn $inputFile --transport Tcp --host 127.0.0.1 --port $port --output-directory $raw
    if($LASTEXITCODE -ne 0){throw 'Standalone raw PRN test failed.'}
    $client=$accept.GetAwaiter().GetResult();$client.ReceiveTimeout=5000
    $stream=$client.GetStream();$buffer=[IO.MemoryStream]::new()
    try{$stream.CopyTo($buffer);$received=$buffer.ToArray()}finally{$buffer.Dispose();$stream.Dispose();$client.Dispose();$client=$null}
    if([BitConverter]::ToString($received) -cne [BitConverter]::ToString($original)){throw 'Standalone TCP sender changed PRN bytes.'}
    $report=Get-Content (Get-ChildItem $raw -Filter '*.json').FullName -Raw|ConvertFrom-Json
    if(!$report.RawPrn -or !$report.TransferAccepted -or $report.PlcConnections -ne 0 -or $report.SqlConnections -ne 0 -or
        $report.PhysicalPrintConfirmed -or $report.AutomaticRetry -or $null -ne $report.CopiesRequested){throw 'Invalid raw PRN receipt.'}
    if((Get-FileHash (Get-ChildItem $raw -Filter '*.prn').FullName).Hash -cne (Get-FileHash $inputFile).Hash){throw 'Archived raw PRN changed.'}
    $samples=Join-Path $package 'LabelConvert/Samples'
    $preview=Join-Path $directory 'mxl-preview'
    & $exe --print-test --input "$samples/roll-qr.mxl" --profile "$samples/roll-qr.profile.json" --data "$samples/roll-qr.demo-data.json" --dpi 300 --preview-only --allow-font-substitution --output-directory $preview
    if($LASTEXITCODE -ne 0){throw 'Standalone MXL preview failed without SQL/PLC.'}
    $report=Get-Content (Get-ChildItem $preview -Filter '*.json').FullName -Raw|ConvertFrom-Json
    if(!$report.PreviewOnly -or $report.TransferAccepted -or $report.SqlConnections -ne 0 -or $report.PlcConnections -ne 0 -or
        @(Get-ChildItem $preview -Filter '*.png').Count -ne 1 -or @(Get-ChildItem $preview -Filter '*.prn').Count -ne 0){throw 'MXL preview sent or generated printer-language data.'}
    $missing=Join-Path $directory 'missing-queue'
    & $exe --print-test --input "$samples/roll-qr.mxl" --profile "$samples/roll-qr.profile.json" --data "$samples/roll-qr.demo-data.json" --dpi 300 --printer 'PackLabelling-NoSuchPrinter-7d198fc74b' --allow-font-substitution --output-directory $missing
    if($LASTEXITCODE -ne 1){throw 'Missing Windows printer queue was accepted.'}
    $report=Get-Content (Get-ChildItem $missing -Filter '*.json').FullName -Raw|ConvertFrom-Json
    if(!$report.Error -or $report.TransferAccepted -or $report.PhysicalPrintConfirmed -or $report.AutomaticRetry -or $report.SqlConnections -ne 0 -or $report.PlcConnections -ne 0){throw 'Failed GDI print was acknowledged/retried.'}
    Write-Host 'PASS: standalone PRN TCP byte-for-byte, MXL preview without PLC/SQL, and missing GDI queue without retry.'
}finally {
    if($client){$client.Dispose()};if($listener){$listener.Stop()}
    if(Test-Path -LiteralPath $directory){Remove-Item -LiteralPath $directory -Recurse -Force}
}
