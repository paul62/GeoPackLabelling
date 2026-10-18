#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$InstallerDirectory)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:OS -ne 'Windows_NT'){throw 'Run only on an isolated disposable Windows CI machine.'}
$folder=(Resolve-Path $InstallerDirectory).Path
$exe=Get-ChildItem -LiteralPath $folder -Filter '*-Setup-x64.exe'|Select-Object -First 1
if(!$exe){throw 'Installer EXE is missing.'}
$build=Get-Content ($exe.FullName+'.build.json') -Raw|ConvertFrom-Json
if($build.Commit -cne $env:GITHUB_SHA -or !$build.Offline -or (Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $build.SetupSha256){throw 'Installer commit/hash/offline flag differs.'}
$target=Join-Path $env:ProgramFiles 'PackLabelling Installer CI'
$firewallName='PackLabelling installer offline CI'
function Run-Installer([int]$ExpectedExit=0) {
    # /D must be last and is intentionally unquoted according to NSIS command-line syntax.
    $p=Start-Process -FilePath $exe.FullName -ArgumentList @('/S','/ACCEPTSQLLICENSE=1','/STATIONID=installer-ci-01',('/D='+$target)) -Wait -PassThru
    if($p.ExitCode -ne $ExpectedExit){throw ('Installer exit code differs: '+$p.ExitCode+' expected '+$ExpectedExit)}
}
function Request-Service([string]$Kind,[string]$Marker='',[string]$UnitKind='',[Nullable[bool]]$Enabled=$null) {
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.','PackLabelling.Equipment',[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(5000);$id=[guid]::NewGuid().ToString();$request=@{id=$id;kind=$Kind}
        if($Marker){$request.marker=$Marker}
        if($UnitKind){$request.unitKind=$UnitKind}
        if($null -ne $Enabled){$request.enabled=[bool]$Enabled}
        $bytes=[Text.Encoding]::UTF8.GetBytes(($request|ConvertTo-Json -Compress));$prefix=[BitConverter]::GetBytes([int]$bytes.Length)
        $pipe.Write($prefix,0,4);$pipe.Write($bytes,0,$bytes.Length);$pipe.Flush()
        function Read-Bytes([int]$Count){
            $buffer=New-Object byte[] $Count;$offset=0
            while($offset -lt $Count){$t=$pipe.ReadAsync($buffer,$offset,$Count-$offset);if(!$t.Wait(5000)){throw 'IPC timed out.'};$n=$t.Result;if(!$n){throw 'IPC disconnected.'};$offset+=$n}
            return ,$buffer
        }
        $n=[BitConverter]::ToInt32((Read-Bytes 4),0);if($n -lt 1 -or $n -gt 8388608){throw 'IPC frame invalid.'}
        $reply=[Text.Encoding]::UTF8.GetString((Read-Bytes $n))|ConvertFrom-Json
        if($reply.id -ne $id){throw 'IPC request correlation mismatch.'};return $reply
    } finally {$pipe.Dispose()}
}
function Wait-Snapshot([scriptblock]$Condition) {
    $deadline=[DateTime]::UtcNow.AddSeconds(25)
    do {$reply=Request-Service 'Snapshot';if(&$Condition $reply.snapshot){return $reply.snapshot};Start-Sleep -Milliseconds 250}while([DateTime]::UtcNow -lt $deadline)
    throw 'Timed out waiting for the expected simulated equipment state.'
}
function Open-AppSql {
    Add-Type -AssemblyName System.Data
    $config=Get-Content (Join-Path $target 'Service/LocalConfig/appsettings.Local.json') -Raw|ConvertFrom-Json
    $c=[Data.SqlClient.SqlConnection]::new($config.LocalSqlConnectionString);$c.Open();return $c
}
function Scalar([string]$Sql){$c=Open-AppSql;try{$q=$c.CreateCommand();$q.CommandText=$Sql;try{return $q.ExecuteScalar()}finally{$q.Dispose()}}finally{$c.Dispose()}}
$rules=@()
try {
    # Deny Internet access for the setup executable and its download-capable children.
    # SQL setup runs with UpdateEnabled=False and bundled Core media; local SQL uses shared memory.
    foreach($program in @($exe.FullName,(Join-Path $env:windir 'System32/WindowsPowerShell/v1.0/powershell.exe'),(Join-Path $env:ProgramData 'PackLabelling/Installer/SqlMedia/setup.exe'),(Join-Path $env:windir 'System32/msiexec.exe'),(Join-Path $env:windir 'SysWOW64/msiexec.exe'))){
        $rules+=New-NetFirewallRule -DisplayName $firewallName -Direction Outbound -Action Block -Program $program -Profile Any
    }
    $mutex=[Threading.Mutex]::new($false,'Global\PackLabelling.Setup')
    try {Run-Installer -ExpectedExit 2} finally {$mutex.Dispose()}
    $denied=Start-Process -FilePath $exe.FullName -ArgumentList @('/S',('/D='+$target)) -Wait -PassThru
    if($denied.ExitCode -ne 2 -or (Test-Path $target)){throw 'Silent install without SQL license acceptance was not rejected before changes.'}
    Run-Installer
    if((Get-Service 'PackLabelling.Equipment').Status -ne 'Running'){throw 'Installed equipment service is not running.'}
    $configPath=Join-Path $target 'Service/LocalConfig/appsettings.Local.json'
    $credentialPath=Join-Path $target 'Service/LocalConfig/database-credentials.json'
    $before=Get-Content $credentialPath -Raw|ConvertFrom-Json
    $config=Get-Content $configPath -Raw|ConvertFrom-Json
    if(!$config.Simulation -or $config.StationId -ne 'installer-ci-01'){throw 'Initial simulation/station configuration differs.'}
    $sequence=Scalar "INSERT marking.requests(request_key,stage,updated_utc) VALUES(N'installer-preserve',0,SYSUTCDATETIME()); SELECT NEXT VALUE FOR marking.job_sequence;"
    $custom=[guid]::NewGuid().ToString('N');$config|Add-Member NoteProperty InstallerPreserveTest $custom
    [IO.File]::WriteAllText($configPath,($config|ConvertTo-Json -Depth 40),[Text.UTF8Encoding]::new($false))
    [void](Wait-Snapshot {param($s) $s.databaseConnected -and !($s.plcs|Where-Object {!$_.canCommand})})
    $disabled=Request-Service -Kind 'SetMarking' -UnitKind 'Pallet' -Enabled $false
    if(!$disabled.accepted -or $disabled.snapshot.marking.palletEnabled){throw 'Pallet disable did not reach the installed service.'}
    foreach($side in @('PalletSide1','PalletSide2')){if((Request-Service 'Print' $side).accepted){throw 'Disabled pallet side admitted a print.'}}
    $printed=Request-Service 'Print' 'Roll';if(!$printed.accepted){throw ('Simulated print rejected: '+$printed.message)}
    [void](Wait-Snapshot {param($s) ($s.markers|Where-Object {$_.id -eq 'Roll'}).canApply})
    if((Request-Service -Kind 'SetMarking' -UnitKind 'Roll' -Enabled $false).accepted){throw 'Marking disable discarded an unapplied printed job.'}
    Run-Installer -ExpectedExit 1
    if((Get-Service 'PackLabelling.Equipment').Status -ne 'Running' -or !((Request-Service 'Snapshot').snapshot.markers|Where-Object {$_.id -eq 'Roll'}).canApply){throw 'Rejected update interrupted an unapplied printed job.'}
    $applied=Request-Service 'Apply' 'Roll';if(!$applied.accepted){throw 'Simulated application rejected.'}
    [void](Wait-Snapshot {param($s) !($s.markers|Where-Object {$_.busy -or $_.canApply})})
    Run-Installer
    if((Request-Service 'Snapshot').snapshot.marking.palletEnabled){throw 'Update lost saved marking mode.'}
    $after=Get-Content $credentialPath -Raw|ConvertFrom-Json
    $config=Get-Content $configPath -Raw|ConvertFrom-Json
    if($after.Password -cne $before.Password -or $config.InstallerPreserveTest -cne $custom -or $config.StationId -ne $before.StationId){throw 'Repeat setup changed password, station or custom configuration.'}
    $next=Scalar "IF (SELECT COUNT(*) FROM marking.requests WHERE request_key=N'installer-preserve')<>1 THROW 51000,'Installer lost history.',1; SELECT NEXT VALUE FOR marking.job_sequence;"
    if($next -le $sequence){throw 'Installer reset the sequence.'}
    $uninstaller=Join-Path $target 'Uninstall.exe'
    # _?= keeps the uninstaller in the same process so waiting is reliable in CI.
    $p=Start-Process -FilePath $uninstaller -ArgumentList @('/S',('_?='+$target)) -Wait -PassThru
    if($p.ExitCode -ne 0){throw 'Uninstaller failed.'}
    if(Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue){throw 'Uninstaller left the application service registered.'}
    if(!(Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue) -or !(Test-Path $credentialPath) -or !(Test-Path $configPath)){throw 'Uninstaller removed database engine or protected configuration.'}
    if((Scalar "SELECT COUNT(*) FROM marking.requests WHERE request_key=N'installer-preserve'") -ne 1){throw 'Uninstaller removed local history.'}
    Run-Installer
    if((Get-Content $credentialPath -Raw|ConvertFrom-Json).Password -cne $before.Password){throw 'Reinstall changed the existing SQL login password.'}
    if((Request-Service 'Snapshot').snapshot.marking.palletEnabled){throw 'Reinstall lost saved marking mode.'}
    # Existing SQL setup regression suite covers privileges, quote handling, wrong passwords and station reassignment.
    Stop-Service 'PackLabelling.Equipment'
    & (Join-Path $PSScriptRoot 'check-sql-express-setup.ps1')
    Start-Service 'PackLabelling.Equipment'
    $summary=[ordered]@{Passed=$true;Commit=$env:GITHUB_SHA;SetupSha256=$build.SetupSha256;Cases=@('parallel setup is rejected','single embedded EXE','fresh SQL Express and restricted login','running service and paused IPC','update with an unapplied print is rejected without stopping service','blocked outbound setup traffic','repeat preserves password/config/history/sequence','uninstall retains SQL/data/credentials','reinstall preserves login','real Express setup regression suite','marking switches block both pallet sides and preserve pending rolls','marking mode survives update, service restart, uninstall and reinstall')}
    [IO.File]::WriteAllText((Join-Path $folder 'installer-test-summary.json'),($summary|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    Write-Host 'PASS: complete offline EXE, fresh install, repeat/update, uninstall, reinstall, database retention and service IPC.'
} finally {
    foreach($rule in $rules){Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue}
}


