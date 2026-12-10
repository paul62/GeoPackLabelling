#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$ScreenSaverPath)
$ErrorActionPreference='Stop'
$saver=(Resolve-Path -LiteralPath $ScreenSaverPath).Path
$ui=$null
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
$probeName='PackLabelling.ScreenSaverCheck.'+[guid]::NewGuid().ToString('N')
$servers=@(0..1 | ForEach-Object {
    [IO.Pipes.NamedPipeServerStream]::new($probeName,[IO.Pipes.PipeDirection]::InOut,2,[IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous)
})
try {
    [Threading.Tasks.Task[]]$connections=@($servers | ForEach-Object {$_.WaitForConnectionAsync()})
    $start=[Diagnostics.ProcessStartInfo]::new($saver,"/s --pipe $probeName")
    $start.UseShellExecute=$false
    $ui=[Diagnostics.Process]::Start($start)
    $connected=[Threading.Tasks.Task]::WaitAny($connections,15000)
    if($connected -lt 0){throw 'The screen saver did not connect to the test pipe.'}
    $connections[$connected].GetAwaiter().GetResult()
    $pipe=$servers[$connected]
    $count=[BitConverter]::ToInt32((Read-PipeBytes 4),0)
    if($count -lt 1 -or $count -gt 8192){throw 'Invalid screen saver request length.'}
    $request=[Text.Encoding]::UTF8.GetString((Read-PipeBytes $count)) | ConvertFrom-Json
    if($request.kind -cne 'Snapshot' -or $connections[1-$connected].Wait(700)) {
        throw 'The screen saver attempted to register an operator window.'
    }
    Write-Host 'PASS: the packaged screen saver reads snapshots without registering operator presence.'
} finally {
    if($ui -and !$ui.HasExited){$ui.Kill();$ui.WaitForExit()}
    $ui=$null
    foreach($server in $servers){$server.Dispose()}
    $pipe=$null
}
