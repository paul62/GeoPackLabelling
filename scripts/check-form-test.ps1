param([string]$PackageDirectory='artifacts/FormTest')
$ErrorActionPreference='Stop'
$package=(Resolve-Path $PackageDirectory).Path
$exe=Join-Path $package 'PackLabelling.WinForms.exe'
$receipt=Get-Content (Join-Path $package 'form-test-build.json') -Raw | ConvertFrom-Json
if(!$receipt.FormTestOnly -or !$receipt.SelfContained -or $receipt.ExternalServices -or $receipt.PersistentStorage){throw 'Wrong form-test build identity.'}
$normal=$null;$check=$null;$server=$null
try {
    # An equipment pipe is deliberately available. The form must never connect to it.
    $server=[IO.Pipes.NamedPipeServerStream]::new('PackLabelling.Equipment',[IO.Pipes.PipeDirection]::InOut,1,[IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous)
    $connection=$server.WaitForConnectionAsync()
    $normal=Start-Process $exe -WorkingDirectory $package -PassThru
    if(!$normal.WaitForInputIdle(30000)){throw 'Form did not reach its message loop.'}
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do {$normal.Refresh();if($normal.HasExited){throw 'Form exited unexpectedly.'};if($normal.MainWindowTitle -like '*ТЕСТ ФОРМЫ*'){break};Start-Sleep -Milliseconds 200} while([DateTime]::UtcNow -lt $deadline)
    if($normal.MainWindowTitle -notlike '*ТЕСТ ФОРМЫ*' -or !$normal.Responding){throw 'The EXE did not default to isolated form-test mode.'}
    if($connection.IsCompleted -or $server.IsConnected){throw 'Form-only EXE attempted to contact an equipment service.'}
    [void]$normal.CloseMainWindow();if(!$normal.WaitForExit(5000)){throw 'Form did not close.'}
    New-Item -ItemType Directory -Force artifacts/FormTestChecks | Out-Null
    $image=Join-Path (Get-Location) 'artifacts/FormTestChecks/form.png'
    $check=Start-Process $exe -ArgumentList @('--check-layout',('"'+$image+'"')) -WorkingDirectory $package -PassThru
    if(!$check.WaitForExit(60000)){throw 'Form tab/catalog checks timed out.'}
    if($check.ExitCode -ne 0) {
        if(Test-Path ($image+'.error.txt')){Get-Content ($image+'.error.txt') | Write-Host}
        throw 'Form-only native checks failed.'
    }
    foreach($file in @($image,($image+'.json'))+(0..5 | ForEach-Object {$image+'.tab-'+$_+'.png'})){if(!(Test-Path $file)){throw ('Missing form check image/receipt: '+$file)}}
    if($connection.IsCompleted -or $server.IsConnected){throw 'Tab actions contacted the equipment service.'}
    if(Get-Process -Name 'PackLabelling.Service' -ErrorAction SilentlyContinue){throw 'Form started an equipment process.'}
    Write-Host 'PASS: form-only double-click startup, six embedded tabs, all article rows/fields, full values, stale refresh checks and zero equipment IPC connections.'
} finally {
    foreach($process in @($normal,$check)){if($process -and !$process.HasExited){[void]$process.CloseMainWindow();if(!$process.WaitForExit(3000)){$process.Kill()}}}
    if($server){$server.Dispose()}
}
