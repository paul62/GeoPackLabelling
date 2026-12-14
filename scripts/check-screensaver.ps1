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

Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class PackLabellingPreviewHost
{
    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint relationship);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    public static extern bool DestroyWindow(IntPtr handle);

    public static bool ContainsPreview(IntPtr parent, uint expectedProcess)
    {
        IntPtr child = GetWindow(parent, 5); // GW_CHILD
        uint process;
        return child != IntPtr.Zero && GetWindowThreadProcessId(child, out process) != 0 && process == expectedProcess;
    }

    public static IntPtr Open()
    {
        IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-1)); // DPI_AWARENESS_CONTEXT_UNAWARE
        if (previous == IntPtr.Zero)
            return IntPtr.Zero;
        try {
            return CreateWindowExW(0, "STATIC", "Screen saver preview host", 0x80000000,
                0, 0, 240, 150, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        } finally {
            SetThreadDpiAwarenessContext(previous);
        }
    }
}
'@
foreach($prefix in @('/p ','/p:')) {
    $parent=[PackLabellingPreviewHost]::Open()
    if($parent -eq [IntPtr]::Zero){throw 'Could not create the DPI-unaware preview host.'}
    try {
        $previewArguments=$prefix+$parent.ToInt64().ToString([Globalization.CultureInfo]::InvariantCulture)
        $start=[Diagnostics.ProcessStartInfo]::new($saver,$previewArguments)
        $start.UseShellExecute=$false
        $ui=[Diagnostics.Process]::Start($start)
        $deadline=[DateTime]::UtcNow.AddSeconds(12)
        $attached=$false
        do {
            [Windows.Forms.Application]::DoEvents()
            $attached=[PackLabellingPreviewHost]::ContainsPreview($parent,[uint32]$ui.Id)
            if($attached -or $ui.HasExited){break}
            Start-Sleep -Milliseconds 50
        } while([DateTime]::UtcNow -lt $deadline)
        if($ui.HasExited){throw "The screen saver preview exited with $($ui.ExitCode) for $previewArguments."}
        if(!$attached){throw "The process is running but did not attach its preview for $previewArguments."}
        if(![PackLabellingPreviewHost]::DestroyWindow($parent)){throw 'Could not close the preview host.'}
        $parent=[IntPtr]::Zero
        if(!$ui.WaitForExit(5000) -or $ui.ExitCode -ne 0){throw 'The screen saver preview did not exit after its host closed.'}
    } finally {
        if($parent -ne [IntPtr]::Zero){[void][PackLabellingPreviewHost]::DestroyWindow($parent)}
        if($ui -and !$ui.HasExited){$ui.Kill();$ui.WaitForExit()}
        $ui=$null
    }
}
Write-Host 'PASS: screen saver preview opens in a DPI-unaware window owned by another process and exits when it closes.'
