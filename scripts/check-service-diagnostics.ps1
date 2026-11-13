#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$PackageDirectory,[Parameter(Mandatory=$true)][string]$FixtureDirectory)
$ErrorActionPreference='Stop'
$temporary=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-diagnostics-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=Join-Path $FixtureDirectory 'PackLabelling.FixtureHost.exe'
    $logDirectory=Join-Path $temporary 'worker-log'
    $start.Arguments='--check-diagnostic-worker-failure "'+$logDirectory+'"'
    $start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardError=$true;$start.RedirectStandardOutput=$true
    $child=[Diagnostics.Process]::new();$child.StartInfo=$start
    try {
        if(!$child.Start()){throw 'Fatal worker fixture did not start.'}
        $stdout=$child.StandardOutput.ReadToEndAsync();$stderr=$child.StandardError.ReadToEndAsync()
        if(!$child.WaitForExit(15000)){$child.Kill();$child.WaitForExit();throw 'Fatal worker did not stop the process.'}
        if($child.ExitCode -ne 1){throw ('Fatal worker returned '+$child.ExitCode)}
        [void]$stdout.GetAwaiter().GetResult();[void]$stderr.GetAwaiter().GetResult()
        $logs=@(Get-ChildItem -LiteralPath $logDirectory -File -Filter 'service-*.log')
        if($logs.Count -ne 1){throw 'Fatal worker did not persist a crash log.'}
        $text=[IO.File]::ReadAllText($logs[0].FullName,[Text.Encoding]::UTF8)
        foreach($expected in @('Background worker failed: DiagnosticFaultWorker','fixture worker crash','fixture inner failure','Windows/host logging also failed.','Process exit; code=1')) {
            if(!$text.Contains($expected)){throw ('Worker crash log lost: '+$expected)}
        }
    } finally {$child.Dispose()}
    $collector=Join-Path $PackageDirectory 'scripts/collect-service-diagnostics.ps1'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $collector -OutputDirectory (Join-Path $temporary 'report')
    if($LASTEXITCODE -ne 0){throw 'Standalone service diagnostic collector failed.'}
    $reports=@(Get-ChildItem (Join-Path $temporary 'report') -File -Filter 'ServiceDiagnostics-*.txt')
    if($reports.Count -ne 1 -or $reports[0].Length -lt 200){throw 'Collector did not create a useful report.'}
    $text=[IO.File]::ReadAllText($reports[0].FullName,[Text.Encoding]::UTF8)
    if(!$text.Contains('PackLabelling.Service.exe') -or !$text.Contains('Файловые журналы службы')){throw 'Report omitted package/runtime or file log diagnostics.'}
    Write-Host 'PASS: fatal worker logs survive failed Windows logging, flush before process exit, and read-only standalone collector produces a report.'
} finally {if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary -Recurse -Force}}
