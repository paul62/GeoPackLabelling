#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$PackageDirectory)
$ErrorActionPreference='Stop'
$package=(Resolve-Path -LiteralPath $PackageDirectory).Path
$temporary=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-production-'+[guid]::NewGuid().ToString('N')+'.json')
try {
    foreach($legacyFlag in @($false,$true)) {
        $config=[IO.File]::ReadAllText((Join-Path $package 'Service/appsettings.json'))|ConvertFrom-Json
        if($legacyFlag){$config.Simulation=$true}else{$config.PSObject.Properties.Remove('Simulation')}
        $config.LocalSqlConnectionString='';$config.ConnectionString=''
        [IO.File]::WriteAllText($temporary,($config|ConvertTo-Json -Depth 40),[Text.UTF8Encoding]::new($false))
        $start=[Diagnostics.ProcessStartInfo]::new()
        $start.FileName=Join-Path $package 'Service/PackLabelling.Service.exe'
        $start.Arguments='--config "'+$temporary+'"'
        $start.UseShellExecute=$false;$start.CreateNoWindow=$true
        $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
        $start.StandardOutputEncoding=[Text.UTF8Encoding]::new($false,$true)
        $start.StandardErrorEncoding=$start.StandardOutputEncoding
        $start.EnvironmentVariables['PACKLABELLING_LOCAL_SQL_CONNECTION']=' '
        $start.EnvironmentVariables['PACKLABELLING_SQL_CONNECTION']=' '
        $child=[Diagnostics.Process]::new();$child.StartInfo=$start
        try {
            if(!$child.Start()){throw 'Production process did not start.'}
            $stdout=$child.StandardOutput.ReadToEndAsync();$stderr=$child.StandardError.ReadToEndAsync()
            if(!$child.WaitForExit(15000)){$child.Kill();$child.WaitForExit();throw 'Production service fell back to a simulated host without SQL.'}
            $text=$stderr.GetAwaiter().GetResult()
            if($child.ExitCode -ne 1 -or !$text.Contains('Настройте реальную локальную SQL Server Express')){throw 'Production mode did not require the real local SQL database.'}
            $logLine=@($text -split "`n" | Where-Object {$_ -like 'Журнал запуска: *'})
            if($logLine.Count -ne 1){throw 'A startup failure did not report an independent log file.'}
            $logPath=$logLine[0].Substring('Журнал запуска: '.Length).Trim()
            $log=[IO.File]::ReadAllText($logPath,[Text.Encoding]::UTF8)
            if(!$log.Contains('pid='+$child.Id) -or !$log.Contains('stage=validate-local-database-identity') -or !$log.Contains('InvalidOperationException') -or !$log.Contains('Main completed; code=1')){throw 'Early production failure lost its stage, exception or exit code.'}
            [void]$stdout.GetAwaiter().GetResult()
        } finally {$child.Dispose()}
    }
    Write-Host 'PASS: production EXE requires real SQL and logs early failure, stage, full exception and exit code without a visible console.'
} finally {if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary}}
