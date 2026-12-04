#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$InstallerDirectory,[string]$ApplicationCommit=$env:GITHUB_SHA)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:OS -ne 'Windows_NT'){throw 'Run only on an isolated disposable Windows CI machine.'}
$folder=(Resolve-Path $InstallerDirectory).Path
$exe=Get-ChildItem -LiteralPath $folder -Filter '*-Setup-x64.exe'|Select-Object -First 1
if(!$exe){throw 'Installer EXE is missing.'}
$build=Get-Content ($exe.FullName+'.build.json') -Raw|ConvertFrom-Json
if($build.Commit -cne $ApplicationCommit -or $build.InstallerCommit -cne $env:GITHUB_SHA -or !$build.Offline -or (Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $build.SetupSha256){throw 'Installer commit/hash/offline flag differs.'}
$target=Join-Path $env:ProgramFiles 'PackLabelling Installer CI'
$firewallName='PackLabelling installer offline CI'
function Run-Installer([int]$ExpectedExit=0) {
    # /D must be last and is intentionally unquoted according to NSIS command-line syntax.
    $p=Start-Process -FilePath $exe.FullName -ArgumentList @('/S','/ACCEPTSQLLICENSE=1','/STATIONID=installer-ci-01',('/D='+$target)) -Wait -PassThru
    if($p.ExitCode -ne $ExpectedExit){throw ('Installer exit code differs: '+$p.ExitCode+' expected '+$ExpectedExit)}
}
function Request-Snapshot([string]$PipeName='PackLabelling.Equipment') {
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$PipeName,[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(5000);$id=[guid]::NewGuid().ToString();$request=@{id=$id;kind='Snapshot'}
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
    do {$reply=Request-Snapshot;if(&$Condition $reply.snapshot){return $reply.snapshot};Start-Sleep -Milliseconds 250}while([DateTime]::UtcNow -lt $deadline)
    throw 'Timed out waiting for the installed production service and local database.'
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
    Write-Host 'Installing a fresh station from the embedded SQL Express media.'
    Run-Installer
    if((Get-Service 'PackLabelling.Equipment').Status -ne 'Running'){throw 'Installed equipment service is not running.'}
    $configPath=Join-Path $target 'Service/LocalConfig/appsettings.Local.json'
    $credentialPath=Join-Path $target 'Service/LocalConfig/database-credentials.json'
    $before=Get-Content $credentialPath -Raw|ConvertFrom-Json
    $config=Get-Content $configPath -Raw|ConvertFrom-Json
    if($config.Simulation -or $config.StationId -ne 'installer-ci-01' -or
        $config.Markers.Count -ne 3 -or ($config.Markers|Where-Object {$_.Transport -ne 'WindowsDriver'}) -or
        ($config.Plcs|Where-Object {$_.EndpointUrl})){throw 'Production commissioning defaults differ.'}
    [void](Wait-Snapshot {param($s) $s.databaseConnected -and !$s.running -and !$s.simulation})
    $sqlMajor=Scalar "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)"
    if([int]$sqlMajor -ne [int]($build.SqlVersion.Split('.')[0])){throw 'The installed SQL version differs from the bundled media.'}
    if((Scalar "SELECT CAST(SERVERPROPERTY('EngineEdition') AS int)") -ne 4){throw 'SQL Server Express was not installed.'}
    if((Scalar "SELECT IS_SRVROLEMEMBER('sysadmin')") -ne 0){throw 'The application login has elevated SQL privileges.'}
    $shared=Join-Path $env:ProgramData 'PackLabelling/Templates'
    if(!(Test-Path -LiteralPath $shared)){throw 'The shared template folder was not created.'}
    $testTemplate=Join-Path $shared 'installer-preserve.txt'
    [IO.File]::WriteAllText($testTemplate,'keep')
    $fontSources=Get-Content -LiteralPath (Join-Path $target 'Fonts/sources.json') -Raw|ConvertFrom-Json
    foreach($font in $fontSources|Where-Object {$_.path -like '*.ttf'}){
        $file=Join-Path (Join-Path $env:windir 'Fonts') ([IO.Path]::GetFileName($font.path))
        if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne $font.sha256){throw 'Bundled font was not installed.'}
    }
    $sequence=Scalar "INSERT marking.requests(request_key,stage,updated_utc) VALUES(N'installer-preserve',0,SYSUTCDATETIME()); SELECT NEXT VALUE FOR marking.job_sequence;"
    $custom=[guid]::NewGuid().ToString('N')
    $config|Add-Member NoteProperty InstallerPreserveTest $custom
    [IO.File]::WriteAllText($configPath,($config|ConvertTo-Json -Depth 40),[Text.UTF8Encoding]::new($false))
    $appKey='HKLM:\SOFTWARE\PackLabelling'
    $key=Join-Path $appKey 'Configuration'
    New-Item -Path $key -Force|Out-Null
    foreach($registryKey in @($appKey,$key)){
        New-ItemProperty -Path $registryKey -Name InstallerPreserveTest -Value $custom -Force|Out-Null
    }
    $binary=(Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'").PathName
    Stop-Service 'PackLabelling.Equipment'
    Write-Host 'Updating a station with a stopped service.'
    Run-Installer
    $registered=Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'"
    if($registered.State -ne 'Stopped' -or $registered.PathName -cne $binary){throw 'Upgrade changed the state or registration of the installed service.'}
    Start-Service 'PackLabelling.Equipment'
    [void](Wait-Snapshot {param($s) $s.databaseConnected})
    Write-Host 'Updating a station with a running service.'
    Run-Installer
    [void](Wait-Snapshot {param($s) $s.databaseConnected})
    $after=Get-Content $credentialPath -Raw|ConvertFrom-Json
    $config=Get-Content $configPath -Raw|ConvertFrom-Json
    if($after.Password -cne $before.Password -or $config.InstallerPreserveTest -cne $custom -or $config.StationId -ne $before.StationId){throw 'Repeat setup changed password, station or custom configuration.'}
    foreach($registryKey in @($appKey,$key)){
        if((Get-ItemPropertyValue -Path $registryKey -Name InstallerPreserveTest) -cne $custom){throw 'Repeat setup changed existing station registry settings.'}
    }
    $next=Scalar "IF (SELECT COUNT(*) FROM marking.requests WHERE request_key=N'installer-preserve')<>1 THROW 51000,'Installer lost history.',1; SELECT NEXT VALUE FOR marking.job_sequence;"
    if($next -le $sequence){throw 'Installer reset the sequence.'}
    $uninstaller=Join-Path $target 'Uninstall.exe'
    Write-Host 'Removing the application and checking retained data.'
    $p=Start-Process -FilePath $uninstaller -ArgumentList @('/S',('_?='+$target)) -Wait -PassThru
    if($p.ExitCode -ne 0){throw 'Uninstaller failed.'}
    if(Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue){throw 'Uninstaller left the application service registered.'}
    if(!(Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue) -or !(Test-Path $credentialPath) -or !(Test-Path $configPath)){throw 'Uninstaller removed database engine or protected configuration.'}
    if((Get-Content -LiteralPath $testTemplate -Raw) -cne 'keep'){throw 'Uninstaller removed shared templates.'}
    foreach($registryKey in @($appKey,$key)){
        if((Get-ItemPropertyValue -Path $registryKey -Name InstallerPreserveTest) -cne $custom){throw 'Uninstaller removed station registry settings.'}
    }
    if((Scalar "SELECT COUNT(*) FROM marking.requests WHERE request_key=N'installer-preserve'") -ne 1){throw 'Uninstaller removed local history.'}
    Write-Host 'Reinstalling on the existing SQL Express instance.'
    Run-Installer
    [void](Wait-Snapshot {param($s) $s.databaseConnected})
    if((Get-Content $credentialPath -Raw|ConvertFrom-Json).Password -cne $before.Password){throw 'Reinstall changed the existing SQL login password.'}
    $summary=[ordered]@{
        Passed=$true;Commit=$ApplicationCommit;InstallerCommit=$env:GITHUB_SHA;SetupSha256=$build.SetupSha256
        Cases=@('parallel setup rejected','SQL license accepted explicitly','fresh offline SQL Express and restricted login',
            'running service and local database via IPC','station commissioning defaults','system fonts and shared templates',
            'upgrade preserves stopped and running services','credentials, history and sequence retained',
            'uninstall retains SQL, settings and templates','offline reinstall')
    }
    [IO.File]::WriteAllText((Join-Path $folder 'installer-test-summary.json'),($summary|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    Write-Host 'PASS: complete offline EXE, fresh install, repeat/update, uninstall, reinstall, database retention and service IPC.'
} finally {
    foreach($rule in $rules){Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue}
}

