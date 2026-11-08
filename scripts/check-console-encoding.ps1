#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$PackageDirectory)
$ErrorActionPreference='Stop'
$package=(Resolve-Path -LiteralPath $PackageDirectory).Path
$strictUtf8=[Text.UTF8Encoding]::new($false,$true)
$originalInput=[Console]::InputEncoding
$originalOutput=[Console]::OutputEncoding
$originalPipeline=$OutputEncoding
$originalLocal=$env:PACKLABELLING_LOCAL_SQL_CONNECTION
$originalRemote=$env:PACKLABELLING_SQL_CONNECTION
$reports=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-кодировка-'+[guid]::NewGuid().ToString('N'))

function Invoke-Utf8Process([string]$Executable,[string]$Arguments) {
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$Executable
    $start.Arguments=$Arguments
    $start.UseShellExecute=$false
    $start.RedirectStandardOutput=$true
    $start.RedirectStandardError=$true
    $start.StandardOutputEncoding=$strictUtf8
    $start.StandardErrorEncoding=$strictUtf8
    $child=[Diagnostics.Process]::new()
    $child.StartInfo=$start
    try {
        if(!$child.Start()){throw 'Console process did not start.'}
        $stdout=$child.StandardOutput.ReadToEndAsync()
        $stderr=$child.StandardError.ReadToEndAsync()
        if(!$child.WaitForExit(20000)){$child.Kill();$child.WaitForExit();throw 'Console encoding check timed out.'}
        return [pscustomobject]@{ExitCode=$child.ExitCode;Output=$stdout.GetAwaiter().GetResult();Error=$stderr.GetAwaiter().GetResult()}
    } finally {$child.Dispose()}
}

try {
    # Keep this diagnostic independent of any machine's real SQL configuration.
    $env:PACKLABELLING_LOCAL_SQL_CONNECTION=' '
    $env:PACKLABELLING_SQL_CONNECTION=' '
    New-Item -ItemType Directory -Path $reports | Out-Null
    $config=Join-Path $package 'Service/appsettings.json'
    foreach($codePage in @(437,866,65001)) {
        $legacy=[Text.Encoding]::GetEncoding($codePage)
        [Console]::InputEncoding=$legacy
        [Console]::OutputEncoding=$legacy
        $OutputEncoding=$legacy
        $report=Join-Path $reports ('direct-'+$codePage+'.json')
        $probe=Invoke-Utf8Process (Join-Path $package 'Service/PackLabelling.Service.exe') ('--check-connections --config "'+$config+'" --skip-remote --skip-plc --connection-report "'+$report+'"')
        if($probe.ExitCode -ne 1 -or !$probe.Output.Contains('ПРОВЕРКА ПОДКЛЮЧЕНИЙ') -or !$probe.Output.Contains('Пропущено по --skip-plc.')) {
            throw ('Service diagnostic lost Cyrillic or changed its exit status with code page '+$codePage)
        }
        $converter=Join-Path $package 'LabelConvert/PackLabelling.LabelConvert.exe'
        $help=Invoke-Utf8Process $converter '--help'
        $invalid=Invoke-Utf8Process $converter 'invalid-command'
        if($help.ExitCode -ne 0 -or !$help.Output.Contains('Сохранение файлов') -or $invalid.ExitCode -ne 1 -or !$invalid.Error.Contains('Ошибка преобразования: Команда должна быть')) {
            throw ('Converter stdout/stderr lost Cyrillic with code page '+$codePage)
        }
        [Console]::InputEncoding=$legacy
        [Console]::OutputEncoding=$legacy
        $OutputEncoding=$legacy
        $wrapped=@(& (Join-Path $package 'scripts/check-connections.ps1') -ConfigPath $config -SkipRemote -SkipPlc -ReportDirectory $reports)
        if($LASTEXITCODE -ne 1 -or !(($wrapped -join "`n").Contains('ПРОВЕРКА ПОДКЛЮЧЕНИЙ')) -or !(($wrapped -join "`n").Contains('Пропущено по --skip-remote.'))) {
            throw ('PowerShell native-output decoding lost Cyrillic with code page '+$codePage)
        }
        Write-Host ('PASS: UTF-8 service stdout, converter stdout/stderr and PowerShell wrapper with initial code page '+$codePage)
    }
} finally {
    [Console]::InputEncoding=$originalInput
    [Console]::OutputEncoding=$originalOutput
    $OutputEncoding=$originalPipeline
    [Environment]::SetEnvironmentVariable('PACKLABELLING_LOCAL_SQL_CONNECTION',$originalLocal,'Process')
    [Environment]::SetEnvironmentVariable('PACKLABELLING_SQL_CONNECTION',$originalRemote,'Process')
    if(Test-Path -LiteralPath $reports){Remove-Item -LiteralPath $reports -Recurse -Force}
}
