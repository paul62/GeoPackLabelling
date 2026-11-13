#requires -Version 5.1
param([string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'Diagnostics'}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$report=Join-Path $OutputDirectory ('ServiceDiagnostics-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.txt')
$lines=[Collections.Generic.List[string]]::new()
function Add-Line([string]$Text){$lines.Add($Text)}
function Safe-Text([string]$Text) {
    if($null -eq $Text){return ''}
    return [regex]::Replace($Text,'(?i)\b(password|pwd|access[ _]?token)\s*[:=]\s*(?:"(?:[^"]|"")*"|''(?:[^'']|'''')*''|[^;\r\n]*)','$1=[скрыто]')
}
Add-Line 'PackLabelling: диагностика службы, только чтение'
Add-Line ('UTC: '+[DateTime]::UtcNow.ToString('o'))
Add-Line ('Папка программы: '+$root)
Add-Line ('Windows: '+[Environment]::OSVersion.VersionString+'; ОС x64: '+[Environment]::Is64BitOperatingSystem)
Add-Line 'Служба, SQL, ПЛК и принтеры этим сборщиком не запускаются; конфигурация не изменяется.'
try {
    $service=Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'"
    if($service) {
        Add-Line '--- Регистрация службы ---'
        foreach($key in @('Name','State','StartMode','StartName','ExitCode','ServiceSpecificExitCode','ProcessId','PathName')){Add-Line ($key+': '+(Safe-Text ([string]$service.$key)))}
        $binary=[regex]::Match([string]$service.PathName,'^"([^"
]+)"|^(\S+)')
        if($binary.Success) {
            $registeredExe=if($binary.Groups[1].Success){$binary.Groups[1].Value}else{$binary.Groups[2].Value}
            if($registeredExe -ine (Join-Path $root 'Service/PackLabelling.Service.exe')){Add-Line ('ВНИМАНИЕ: служба зарегистрирована на другой EXE: '+$registeredExe)}
            if(Test-Path -LiteralPath $registeredExe -PathType Leaf){Add-Line ('Версия зарегистрированного EXE: '+(Get-Item -LiteralPath $registeredExe).VersionInfo.FileVersion)}
            else {Add-Line 'Зарегистрированный EXE отсутствует или недоступен.'}
        }
    } else {Add-Line 'Служба PackLabelling.Equipment не зарегистрирована.'}
} catch {Add-Line ('Не удалось прочитать SCM: '+(Safe-Text $_.Exception.Message))}
Add-Line '--- Файлы запуска в этой папке ---'
foreach($name in @('PackLabelling.Service.exe','PackLabelling.Service.dll','PackLabelling.Service.runtimeconfig.json','coreclr.dll','hostfxr.dll','hostpolicy.dll')) {
    $path=Join-Path $root ('Service/'+$name)
    if(Test-Path -LiteralPath $path -PathType Leaf) {
        $file=Get-Item -LiteralPath $path
        Add-Line ($name+': bytes='+$file.Length+'; version='+$file.VersionInfo.FileVersion)
    } else {Add-Line ('ОТСУТСТВУЕТ: '+$path)}
}
Add-Line '--- События Windows за последние сутки ---'
$start=(Get-Date).AddDays(-1)
foreach($log in @('System','Application')) {
    try {
        $events=@(Get-WinEvent -FilterHashtable @{LogName=$log;StartTime=$start} -MaxEvents 2000 -ErrorAction Stop |
            Where-Object {$_.Message -match 'PackLabelling' -or ($log -eq 'System' -and $_.ProviderName -eq 'Service Control Manager' -and $_.Message -match 'PackLabelling Equipment')} |
            Select-Object -First 40)
        if(!$events.Count){Add-Line ($log+': подходящих событий нет.')}
        foreach($event in $events){Add-Line ($event.TimeCreated.ToUniversalTime().ToString('o')+' '+$log+' '+$event.ProviderName+' ID='+$event.Id+' '+(Safe-Text $event.Message))}
    } catch {Add-Line ($log+': события недоступны или отсутствуют: '+(Safe-Text $_.Exception.Message))}
}
Add-Line '--- Файловые журналы службы ---'
$directories=@((Join-Path $env:ProgramData 'PackLabelling/Logs'),(Join-Path $root 'Service/Logs'),(Join-Path ([IO.Path]::GetTempPath()) 'PackLabelling/Logs'),(Join-Path $env:SystemRoot 'Temp/PackLabelling/Logs')) | Select-Object -Unique
$found=$false
foreach($directory in $directories) {
    Add-Line ('Проверена папка: '+$directory)
    try {
        if(!(Test-Path -LiteralPath $directory -PathType Container)){continue}
        $files=@(Get-ChildItem -LiteralPath $directory -File -Filter 'service-*.log*' | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 4)
        foreach($file in $files) {
            $found=$true;Add-Line ('--- '+$file.FullName+' ---')
            foreach($line in (Get-Content -LiteralPath $file.FullName -Encoding UTF8 -Tail 180)){Add-Line (Safe-Text $line)}
        }
    } catch {Add-Line ('Не удалось прочитать журналы: '+(Safe-Text $_.Exception.Message))}
}
if(!$found){Add-Line 'Файловых журналов нет. В старой версии они не создавались; в новой версии их отсутствие может означать сбой до входа в управляемый код или отсутствие прав записи.'}
[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))
Write-Host ('Отчёт сохранён: '+$report)
