#Requires -Version 7.0
param([Parameter(Mandatory)][string]$Msi,[Parameter(Mandatory)][string]$PreviousMsi)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:OS -ne 'Windows_NT') {
    throw 'Run this test only on a disposable Windows CI runner.'
}
$Msi = (Resolve-Path -LiteralPath $Msi).Path
$PreviousMsi = (Resolve-Path -LiteralPath $PreviousMsi).Path
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'CI must be elevated.' }

function Prepare-Sql {
    $directory = Join-Path $env:RUNNER_TEMP 'packlabelling-test-sql'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $download = Join-Path $directory 'SQL-SSEI-Expr.exe'
    Invoke-WebRequest 'https://go.microsoft.com/fwlink/?linkid=2216019&clcid=0x409' -OutFile $download
    function Assert-Microsoft($File) {
        $signature = Get-AuthenticodeSignature -LiteralPath $File
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
            throw 'The SQL test prerequisite must be signed by Microsoft.'
        }
    }
    function Run-Checked($File, $Arguments) {
        $process = Start-Process -FilePath $File -ArgumentList $Arguments -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "SQL test prerequisite failed ($($process.ExitCode))." }
    }
    Assert-Microsoft $download
    Run-Checked $download @('/Action=Download','/MediaType=Core',('/MediaPath="' + $directory + '"'),'/Quiet','/Language=en-US')
    $media = Get-ChildItem -LiteralPath $directory -Filter 'SQLEXPR*.exe' | Select-Object -First 1
    if (!$media) { throw 'SQL Express full test prerequisite was not downloaded.' }
    Assert-Microsoft $media.FullName
    $files = Join-Path $directory 'media'
    Run-Checked $media.FullName @('/q',('/x:"' + $files + '"'))
    $setup = Join-Path $files 'setup.exe'
    Assert-Microsoft $setup
    $name = if (Get-Service MSSQLSERVER -ErrorAction SilentlyContinue) { 'PACKTEST' } else { 'MSSQLSERVER' }
    Run-Checked $setup @('/Q','/ACTION=Install','/FEATURES=SQLENGINE',("/INSTANCENAME="+$name),
        ('/SQLSYSADMINACCOUNTS="' + $identity.Name + '"'),'/SQLSVCSTARTUPTYPE=Automatic',
        '/TCPENABLED=0','/NPENABLED=0','/UpdateEnabled=False','/IACCEPTSQLSERVERLICENSETERMS')
    return $name
}

function Invoke-Msi($Action, $Log, $Options=@(), $AcceptedCodes=@(0), $Package=$Msi) {
    $logPath = Join-Path $env:RUNNER_TEMP "PackLabelling-msi-$Log.log"
    $process = Start-Process -FilePath "$env:windir\System32\msiexec.exe" -Wait -PassThru -ArgumentList (
        @($Action, ('"' + $Package + '"'), '/qn', '/norestart', '/l*v', ('"' + $logPath + '"')) + $Options)
    if ($process.ExitCode -notin $AcceptedCodes) {
        Get-Content -LiteralPath $logPath -Tail 100 | Write-Host
        throw "$Log failed with Windows Installer code $($process.ExitCode)."
    }
}

function Sql-Value($Statement, $Database='PackLabelling') {
    $server = if ($instance -eq 'MSSQLSERVER') {'lpc:.'} else {'lpc:.\'+$instance}
    $connection = [System.Data.SqlClient.SqlConnection]::new(
        "Server=$server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true")
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        try {
            $command.CommandText = $Statement
            $command.ExecuteScalar()
        } finally { $command.Dispose() }
    } finally { $connection.Dispose() }
}

function Invoke-EquipmentRequest([hashtable]$Payload,[switch]$ExpectRejected) {
    $requestId = [guid]::NewGuid().ToString()
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.','PackLabelling.Equipment',[IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous,[Security.Principal.TokenImpersonationLevel]::Identification)
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(10))
    try {
        $pipe.ConnectAsync($timeout.Token).GetAwaiter().GetResult()
        $Payload.id=$requestId
        $request = [Text.Encoding]::UTF8.GetBytes(($Payload | ConvertTo-Json -Compress))
        $prefix = [BitConverter]::GetBytes([int]$request.Length)
        $pipe.Write($prefix,0,$prefix.Length)
        $pipe.Write($request,0,$request.Length)
        $pipe.Flush()
        $header = [byte[]]::new(4)
        $pipe.ReadExactlyAsync($header,0,4,$timeout.Token).AsTask().GetAwaiter().GetResult()
        $length=[BitConverter]::ToInt32($header,0)
        if ($length -lt 1 -or $length -gt 8388608) { throw 'Invalid database diagnostics response size.' }
        $bytes = [byte[]]::new($length)
        $pipe.ReadExactlyAsync($bytes,0,$length,$timeout.Token).AsTask().GetAwaiter().GetResult()
        $reply=[Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
        if ($reply.id -ne $requestId -or $reply.accepted -ne (-not $ExpectRejected)) { throw "Database check failed: $($reply.message)" }
        return $reply
    } finally { $timeout.Dispose(); $pipe.Dispose() }
}

function Read-DatabaseStatus {
    (Invoke-EquipmentRequest @{kind='CheckDatabaseConnections'}).databaseConnections
}

function Test-PrintedRollExport($ConfigPath,$OriginalConfig,$SqlInstance) {
    $fixture='packlabelling_tests'
    [void](Sql-Value "CREATE DATABASE [$fixture];" master)
    [void](Sql-Value (Get-Content 'sql/008-mssql-erp-bench.sql' -Raw) $fixture)
    [void](Sql-Value @'
CREATE USER [NT AUTHORITY\SYSTEM] FOR LOGIN [NT AUTHORITY\SYSTEM];
GRANT SELECT ON dbo.BF_LabelData TO [NT AUTHORITY\SYSTEM];
'@ $fixture)
    function Add-PrintFixture([string]$Roll,[int]$Batch,[int]$Marker,[int]$Stage,[bool]$Qr,[bool]$Acknowledged) {
        $qrCode=$Roll.PadRight(27,'Q')
        $fields=@{ProductEKN='040041';ProductCode='ARTICLE';QREnabled=([int]$Qr).ToString();ProduceDate='2026-12-07'}
        if($Qr){$fields['УникКод']=$qrCode}
        $unit=@{kind=$(if($Marker -eq 0){'Roll'}else{'Pallet'});number=$Roll;lengthMetres=100;rollCount=1;labelFields=$fields;
            product=@{code='040041';name='CI Article';batch=$Batch.ToString();batchDate='2026-12-07'}}
        $json=($unit | ConvertTo-Json -Compress -Depth 8).Replace("'","''")
        $printed=if($Stage -ge 3){'DATEADD(minute,-1,SYSUTCDATETIME())'}else{'NULL'}
        $applied=if($Stage -eq 4){'SYSUTCDATETIME()'}else{'NULL'}
        [void](Sql-Value "INSERT marking.print_jobs(id,station_id,request_key,marker,unit_json,job_sequence,stage,revision,synced_revision,sent,created_utc,updated_utc,printed_utc,applied_utc) VALUES (NEWID(),N'msi-ci-01',N'fixture/$Roll',$Marker,N'$json',NEXT VALUE FOR marking.job_sequence,$Stage,1,$([int]$Acknowledged),$([int]$Acknowledged),SYSUTCDATETIME(),SYSUTCDATETIME(),$printed,$applied);")
        return $qrCode
    }
    $auto=Add-PrintFixture '000001' 71 0 4 $true $false
    $existing=Add-PrintFixture '000002' 71 0 4 $true $false
    $noQr=Add-PrintFixture '000003' 71 0 4 $false $false
    $unconfirmed=Add-PrintFixture '000004' 71 0 2 $true $false
    $pallet=Add-PrintFixture '000005' 71 1 4 $true $false
    $otherBatch=Add-PrintFixture '000006' 72 0 4 $true $true
    $onlyRemote='OLD001'.PadRight(27,'Q')
    $configuration=$OriginalConfig | ConvertFrom-Json
    $server=if($SqlInstance -eq 'MSSQLSERVER'){'.'}else{'.\'+$SqlInstance}
    $configuration.ConnectionString="Server=$server;Database=$fixture;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
    $configuration.ErpArticles.Enabled=$true
    $configuration | Add-Member -NotePropertyName BatchPolicy -NotePropertyValue @{TimeZoneId='Russian Standard Time'} -Force
    Set-Content -LiteralPath $ConfigPath -Value ($configuration | ConvertTo-Json -Depth 40)
    try {
        Restart-Service 'PackLabelling.Equipment'
        Write-Host 'The catalogue remains reachable while legacy label output is unavailable.'
        $deadline=[DateTime]::UtcNow.AddSeconds(35)
        do {
            $snapshot=(Invoke-EquipmentRequest @{kind='Snapshot'}).snapshot
            if($snapshot.databases.articleSourceConnected -and !$snapshot.databases.remoteConnected){break}
            Start-Sleep -Milliseconds 400
        } while([DateTime]::UtcNow -lt $deadline)
        if(!$snapshot.databases.articleSourceConnected -or $snapshot.databases.remoteConnected){
            throw 'The catalogue connection incorrectly depends on the label output table.'
        }
        if(!$snapshot.databases.lastAttempt.startedUtc -or !$snapshot.databases.lastAttempt.error) {
            throw 'The failed export did not expose the time and result of the last attempt.'
        }
        $printedOnly=Add-PrintFixture '000007' 71 0 3 $true $false
        [void](Sql-Value @'
CREATE TABLE dbo.BF_PrintedLabels
(
 ProductCode varchar(12) NOT NULL, ProductEKN varchar(8) NOT NULL, QREnabled bit NOT NULL,
 QRCode varchar(27) NOT NULL PRIMARY KEY, BatchNumber int NOT NULL,
 BatchDate varchar(10) NOT NULL, ProduceDate datetime2(3) NOT NULL, RollNumber varchar(16) NOT NULL, Registered bit NOT NULL
);
'@ $fixture)
        [void](Sql-Value "INSERT dbo.BF_PrintedLabels VALUES('OLDART','040041',1,'$onlyRemote',71,'07.12.2026','2026-12-07','000091',0),('OLDART','040041',1,'$existing',71,'07.12.2026','2026-12-07','OLD-NUMBER',0); GRANT SELECT, INSERT ON dbo.BF_PrintedLabels TO [NT AUTHORITY\SYSTEM];" $fixture)
        Write-Host 'Continuous synchronization sends pending QR labels and verifies previously acknowledged ones.'
        $deadline=[DateTime]::UtcNow.AddSeconds(35)
        do {
            $sent=Sql-Value "SELECT COUNT(*) FROM dbo.BF_PrintedLabels WHERE QRCode IN ('$auto','$otherBatch')" $fixture
            $confirmed=Sql-Value "SELECT COUNT(*) FROM marking.print_jobs WHERE request_key IN (N'fixture/000001',N'fixture/000002') AND sent=1"
            $snapshot=(Invoke-EquipmentRequest @{kind='Snapshot'}).snapshot
            if($sent -eq 2 -and $confirmed -eq 2 -and $snapshot.databases.pendingRecords -eq 0){break}
            Start-Sleep -Milliseconds 400
        } while([DateTime]::UtcNow -lt $deadline)
        if($sent -ne 2 -or $confirmed -ne 2 -or $snapshot.databases.pendingRecords -ne 0){
            $databaseStatus=(Invoke-EquipmentRequest @{kind='Snapshot'}).snapshot.databases | ConvertTo-Json -Compress
            throw "Automatic export did not verify both sets of QR labels. Database status: $databaseStatus"
        }
        function Assert-ProduceDate([string]$Roll,[string]$Qr) {
            $expected=Sql-Value "SELECT CONVERT(varchar(23),CONVERT(datetime2(3),DATEADD(hour,3,applied_utc)),121) FROM marking.print_jobs WHERE request_key=N'fixture/$Roll'"
            $actual=Sql-Value "SELECT CONVERT(varchar(23),ProduceDate,121) FROM dbo.BF_PrintedLabels WHERE QRCode='$Qr'" $fixture
            if(!$expected -or $actual -cne $expected) {
                throw "ProduceDate for roll $Roll must match local application time. Expected $expected, found $actual."
            }
        }
        Assert-ProduceDate '000001' $auto
        if((Sql-Value "SELECT CONVERT(varchar(23),ProduceDate,121) FROM dbo.BF_PrintedLabels WHERE QRCode='$existing'" $fixture) -cne '2026-12-07 00:00:00.000') {
            throw 'The previously synchronized label was changed.'
        }
        # This historical record arrives after the automatic audit completed its current pass.
        $manual=Add-PrintFixture '000008' 71 0 4 $true $true
        $batchId=Sql-Value "INSERT marking.batches(product_ekn,product_code,batch_number,batch_date,recorded_utc) OUTPUT INSERTED.id VALUES(N'040041',N'040041',71,'2026-12-07',SYSUTCDATETIME());"
        $batch=@{kind='ReconcilePrintedRolls';productEkn='040041';batchNumber='71';batchDate='2026-12-07'}
        $comparison=Invoke-EquipmentRequest $batch
        $first=$comparison.printedRolls
        if($first.local -ne 4 -or $first.withoutQr -ne 1 -or $first.added -ne 0 -or $first.missing -ne 1 -or
            $first.alreadyRecorded -ne 2 -or $first.remoteOnly -ne 1 -or $first.conflicts -ne 0 -or
            !$comparison.snapshot.databases.lastAttempt.startedUtc -or $comparison.snapshot.databases.lastAttempt.missing -ne 1 -or
            (Sql-Value "SELECT COUNT(*) FROM dbo.BF_PrintedLabels WHERE QRCode='$manual'" $fixture) -ne 0){
            throw "Read-only reconciliation returned unexpected results: $($comparison|ConvertTo-Json -Compress -Depth 5)"
        }
        $batch.kind='SendPrintedRolls'
        $send=Invoke-EquipmentRequest $batch
        $again=(Invoke-EquipmentRequest $batch).printedRolls
        if($send.printedRolls.added -ne 1 -or $send.snapshot.databases.lastAttempt.added -ne 1 -or
            $again.added -ne 0 -or $again.alreadyRecorded -ne 3){
            throw 'The separate send did not repair the missing QR idempotently or publish its result.'
        }
        Assert-ProduceDate '000008' $manual
        $products=Invoke-EquipmentRequest @{kind='ListBatchProducts';batchId=[long]$batchId;pageSize=1}
        if($products.batchRollCount -ne 4 -or $products.batchProducts[0].qr -cne $manual -or
            !$products.batchProducts[0].synchronized){
            throw 'Production history lost the QR, synchronization flag or full batch roll count.'
        }
        if((Sql-Value "SELECT COUNT(*) FROM dbo.BF_PrintedLabels WHERE QRCode IN ('$noQr','$unconfirmed','$pallet','$printedOnly')" $fixture) -ne 0 -or
            (Sql-Value "SELECT COUNT(*) FROM dbo.BF_PrintedLabels WHERE QRCode='$manual'" $fixture) -ne 1 -or
            (Sql-Value "SELECT COUNT(*) FROM sys.schemas WHERE name='marking'" $fixture) -ne 0){
            throw 'The export included a non-eligible print or created a remote marking schema.'
        }
    } finally {
        [IO.File]::WriteAllText($ConfigPath,$OriginalConfig,[Text.UTF8Encoding]::new($false))
        Restart-Service 'PackLabelling.Equipment'
    }
}

# The MSI must contain no script custom actions. PowerShell remains a test runner only.
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase($Msi, 0)
$view = $database.OpenView('SELECT `Action`, `Type` FROM `CustomAction`')
$view.Execute()
while ($record = $view.Fetch()) {
    if (($record.IntegerData(2) -band 0x3f) -in 5,6,21,22,37,38,53,54) {
        throw "Script custom action found $($record.StringData(1))."
    }
}
$view.Close()
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($view)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($database)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer)

Write-Host 'Checking how the MSI reports a missing SQL prerequisite.'
$prerequisite = Join-Path $env:RUNNER_TEMP 'PackLabelling-msi-Prerequisite.log'
Invoke-Msi /i Prerequisite @('SQLINSTANCE=NoSuchInstance39') @(1603)
if (!(Select-String -LiteralPath $prerequisite -SimpleMatch 'No local SQL Server instance was found.')) {
    throw 'The missing SQL prerequisite was not reported by the MSI.'
}

Write-Host 'Installing prerequisite SQL Express in Windows Authentication mode.'
$instance = Prepare-Sql
$sqlService = if ($instance -eq 'MSSQLSERVER') {'MSSQLSERVER'} else {'MSSQL$'+$instance}
$beforeAuth = Sql-Value "SELECT CONVERT(int,SERVERPROPERTY('IsIntegratedSecurityOnly'))" master
$beforeSqlStart = Sql-Value 'SELECT sqlserver_start_time FROM sys.dm_os_sys_info' master
if ($beforeAuth -ne 1 -or (Sql-Value "SELECT DB_ID(N'PackLabelling')" master) -isnot [System.DBNull]) {
    throw 'The CI SQL instance must be unconfigured and use Windows authentication.'
}
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\PowerShell'
$hadPolicy = Test-Path $policy
$previousPolicy = (Get-ItemProperty $policy -ErrorAction SilentlyContinue).EnableScripts
if (!$hadPolicy) { New-Item $policy -Force | Out-Null }
New-ItemProperty -Path $policy -Name EnableScripts -Value 0 -PropertyType DWord -Force | Out-Null
$blockedCheck = Join-Path $env:RUNNER_TEMP 'PackLabelling-msi-policy-test.ps1'
Set-Content -LiteralPath $blockedCheck -Value 'exit 44'
$legacy = 'HKLM:\SOFTWARE\PackLabelling'
$application = Join-Path $env:ProgramFiles 'PackLabelling Installer CI'
$localConfig = Join-Path $application 'Service/LocalConfig/appsettings.Local.json'
$shared = Join-Path $env:ProgramData 'PackLabelling/Templates'
try {
    $probe = Start-Process -FilePath "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" -Wait -PassThru -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"' + $blockedCheck + '"'))
    if ($probe.ExitCode -eq 44 -or $probe.ExitCode -eq 0) { throw 'Machine policy did not block PowerShell scripts.' }

    Write-Host 'MSI clean installation with PowerShell blocked.'
    $properties = @('STATIONID=msi-ci-01', ('INSTALLFOLDER="' + $application + '"'))
    if ($instance -ne 'MSSQLSERVER') { $properties += "SQLINSTANCE=$instance" }
    Invoke-Msi /i Fresh $properties
    $service = Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'"
    if ($service.State -ne 'Running' -or $service.StartMode -ne 'Auto' -or $service.StartName -ne 'LocalSystem') {
        throw 'Fresh service does not start automatically as LocalSystem.'
    }
    if ($sqlService -notin (Get-Service 'PackLabelling.Equipment').RequiredServices.Name) { throw 'SQL service dependency was not registered.' }
    if ((Sql-Value "SELECT station_id FROM marking.station_settings WHERE id=1") -ne 'msi-ci-01') { throw 'SQL station setup failed.' }
    if ((Sql-Value "SELECT IS_SRVROLEMEMBER('sysadmin',N'NT AUTHORITY\SYSTEM')" master) -ne 0) { throw 'The installer elevated the service SQL account.' }
    if ((Sql-Value "SELECT IS_ROLEMEMBER('packlabelling_runtime',N'NT AUTHORITY\SYSTEM')") -ne 1) { throw 'The service does not have the PackLabelling database role.' }
    if ((Sql-Value "SELECT CONVERT(int,SERVERPROPERTY('IsIntegratedSecurityOnly'))" master) -ne $beforeAuth -or
        (Sql-Value 'SELECT sqlserver_start_time FROM sys.dm_os_sys_info' master) -ne $beforeSqlStart) { throw 'The installer changed SQL server authentication or restarted it.' }
    $binary = $service.PathName
    $config = Get-Content -LiteralPath $localConfig -Raw
    if ($config -notmatch '(?i)Integrated Security=True' -or $config -match '(?i)password=') { throw 'Wrong default SQL authentication.' }
    $serviceExe = Join-Path $application 'Service/PackLabelling.Service.exe'
    $releaseExe = 'artifacts/Windows-x64/Service/PackLabelling.Service.exe'
    if ((Get-FileHash $serviceExe).Hash -cne (Get-FileHash $releaseExe).Hash) { throw 'Installed service differs from the published binary.' }
    $saver=Join-Path $application 'WinForms/PackLabelling.scr'
    if((Get-FileHash -LiteralPath $saver).Hash -cne (Get-FileHash -LiteralPath 'artifacts/Windows-x64/WinForms/PackLabelling.scr').Hash) {
        throw 'Installed screen saver differs from the published binary.'
    }
    $font = Get-ChildItem -LiteralPath (Join-Path $application 'Fonts') -Recurse -Filter '*.ttf' | Select-Object -First 1
    if (!$font -or !(Test-Path -LiteralPath (Join-Path "$env:windir\Fonts" $font.Name))) { throw 'Label fonts did not install.' }
    if (Get-ChildItem -LiteralPath $application -Recurse -File | Where-Object Extension -in '.ps1','.cmd','.bat','.md','.pdb','.sql','.scl','.mxl','.nuspec') {
        throw 'Extra files were installed by the MSI.'
    }
    $checks = Read-DatabaseStatus
    if (!$checks.local.connected -or $checks.local.error -or $checks.remote.connected -or !$checks.remote.error) {
        throw 'Independent database checks did not report the working local and unconfigured remote connections.'
    }

    $localSettings = $config | ConvertFrom-Json
    $localSettings.ConnectionString = "Server=.;Database=PackLabelling;User ID=packlabelling_ci_no_such_login;Password=fixture_bad_password;Encrypt=True;TrustServerCertificate=True"
    Set-Content -LiteralPath $localConfig -Value ($localSettings | ConvertTo-Json -Depth 40)
    try {
        $operator = Join-Path $application 'WinForms/PackLabelling.WinForms.exe'
        $pidBefore = (Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'").ProcessId
        $process = Start-Process -FilePath $operator -PassThru -ArgumentList @('--service-action','--pipe','PackLabelling.Equipment')
        try {
            if (!$process.WaitForExit(45000)) { throw 'The operator interface did not finish its native service restart.' }
            $restarted = Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'"
            if ($restarted.State -ne 'Running' -or $restarted.ProcessId -eq $pidBefore) {
                throw 'The operator interface did not restart the registered service.'
            }
            $view=Get-ItemPropertyValue 'HKLM:\SOFTWARE\PackLabelling\SettingsView' -Name View
            if($view -match 'fixture_bad_password|Password=|User ID=') {throw 'Shared read-only settings leaked SQL credentials.'}
            if(($view | ConvertFrom-Json).remoteDatabase.server -ne '.') {throw 'The read-only settings view did not preserve the server name.'}
            $checks = Read-DatabaseStatus
            if (!$checks.local.connected -or $checks.remote.connected -or !$checks.remote.error -or
                $checks.remote.error -match 'fixture_bad_password|Подключение не настроено') {
                throw 'A rejected remote login did not return a useful independent database error.'
            }
        } finally {
            if (!$process.HasExited) { $process.Kill() }
            $process.Dispose()
        }
    } finally {
        [IO.File]::WriteAllText($localConfig,$config,[Text.UTF8Encoding]::new($false))
        Restart-Service 'PackLabelling.Equipment'
    }
    Test-PrintedRollExport $localConfig $config $instance
    Set-Content -LiteralPath (Join-Path $shared 'MSI-preserve.txt') -Value 'preserve'
    New-ItemProperty -Path $legacy -Name 'MsiPreserveTest' -Value 39 -Force | Out-Null
    [void](Sql-Value "INSERT marking.requests(request_key,stage,updated_utc) VALUES(N'msi-preserve',0,SYSUTCDATETIME()); SELECT 1;")

    Write-Host 'Repair while the service is running.'
    Sql-Value "ALTER TABLE dbo.LabelData DROP COLUMN PalletLabelTemplate" | Out-Null
    $checks = Read-DatabaseStatus
    if ($checks.local.connected -or $checks.local.error -notmatch 'dbo.LabelData.PalletLabelTemplate') {
        throw 'The local database status did not identify the missing column.'
    }
    Invoke-Msi /fa RunningRepair
    if ((Get-Service 'PackLabelling.Equipment').Status -ne 'Running') { throw 'Repair did not restore the running service.' }

    Write-Host 'Repair while the service is disabled and stopped.'
    Stop-Service 'PackLabelling.Equipment'
    Set-Service 'PackLabelling.Equipment' -StartupType Disabled
    Invoke-Msi /fa StoppedRepair
    $after = Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'"
    if ($after.State -ne 'Stopped' -or $after.StartMode -ne 'Disabled' -or $after.PathName -cne $binary) { throw 'Repair changed the existing service registration.' }
    if ((Get-Content -LiteralPath $localConfig -Raw) -cne $config -or
        (Sql-Value "SELECT COUNT(*) FROM marking.requests WHERE request_key=N'msi-preserve'") -ne 1) { throw 'Repair lost configuration or production data.' }

    Write-Host 'Uninstall and reinstall with the existing SQL database and settings.'
    Invoke-Msi /x Uninstall
    if (Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue) { throw 'MSI left a stale service registration.' }
    if (!(Test-Path -LiteralPath $localConfig) -or !(Test-Path -LiteralPath (Join-Path $shared 'MSI-preserve.txt')) -or
        (Get-ItemPropertyValue -Path $legacy -Name 'MsiPreserveTest') -ne 39 -or
        (Sql-Value "SELECT COUNT(*) FROM marking.requests WHERE request_key=N'msi-preserve'") -ne 1) { throw 'MSI removed station data.' }
    Invoke-Msi /i PreviousVersion $properties -Package $PreviousMsi
    if ((Get-Content -LiteralPath $localConfig -Raw) -cne $config -or
        (Get-Service 'PackLabelling.Equipment').Status -ne 'Running') { throw 'Reinstallation did not use the saved configuration.' }

    $configurationKey = Join-Path $legacy 'Configuration'
    New-Item -Path $configurationKey -Force | Out-Null
    $endpoint = if ($instance -eq 'MSSQLSERVER') {'.'} else {'.\'+$instance}
    $savedSettings = [ordered]@{
        version=1; revision=17; application=($config | ConvertFrom-Json); useSavedDeviceAddresses=$true
        localDatabase=@{server=$endpoint;database='PackLabelling';authentication='Windows';login='';password='';
            additionalParameters='Encrypt=Mandatory;Trust Server Certificate=True;Connect Timeout=5'}
        remoteDatabase=@{server='';database='';authentication='SqlPassword';login='';password='';additionalParameters=''}
    }
    $entropy=[Text.Encoding]::UTF8.GetBytes('PackLabelling.Configuration.v1')
    $savedBytes=[Text.Encoding]::UTF8.GetBytes(($savedSettings | ConvertTo-Json -Depth 40 -Compress))
    $protectedSettings=[Security.Cryptography.ProtectedData]::Protect($savedBytes,$entropy,
        [Security.Cryptography.DataProtectionScope]::LocalMachine)
    New-ItemProperty -Path $configurationKey -Name Active -Value $protectedSettings -PropertyType Binary -Force | Out-Null

    Write-Host "Updating $(Split-Path -Leaf $PreviousMsi) with a legacy local database schema."
    Sql-Value "ALTER TABLE dbo.LabelData DROP COLUMN PalletLabelTemplate; DROP PROCEDURE IF EXISTS marking.delete_empty_batch;" | Out-Null
    if ((Sql-Value "SELECT CASE WHEN COL_LENGTH(N'dbo.LabelData',N'PalletLabelTemplate') IS NULL AND OBJECT_ID(N'marking.delete_empty_batch',N'P') IS NULL THEN 1 ELSE 0 END") -ne 1) {
        throw 'The pre-upgrade schema fixture was not prepared.'
    }
    Invoke-Msi /i Upgrade $properties
    if ((Get-Content -LiteralPath $localConfig -Raw) -cne $config -or
        (Get-Service 'PackLabelling.Equipment').Status -ne 'Running' -or
        (Sql-Value "SELECT COUNT(*) FROM marking.requests WHERE request_key=N'msi-preserve'") -ne 1 -or
        !(Test-Path -LiteralPath (Join-Path $shared 'MSI-preserve.txt'))) { throw 'Upgrade lost station data or did not restart the service.' }
    if ((Sql-Value "SELECT COL_LENGTH(N'dbo.LabelData',N'PalletLabelTemplate')") -ne 200) {
        throw 'The MSI did not restore the missing PalletLabelTemplate column.'
    }
    $deletion = Sql-Value @'
SET XACT_ABORT ON;
BEGIN TRANSACTION;
INSERT marking.batches(product_ekn,product_code,batch_number,batch_date,recorded_utc)
VALUES(N'040041',N'040041',90001,'2026-12-07',SYSUTCDATETIME());
DECLARE @batchId bigint = SCOPE_IDENTITY();
DECLARE @deleted TABLE (is_active bit);
EXECUTE AS USER = 'NT AUTHORITY\SYSTEM';
INSERT @deleted EXEC marking.delete_empty_batch @batchId;
REVERT;
SELECT CASE WHEN EXISTS(SELECT 1 FROM @deleted WHERE is_active=0)
 AND NOT EXISTS(SELECT 1 FROM marking.batches WHERE id=@batchId) THEN 1 ELSE 0 END;
ROLLBACK;
'@
    if ($deletion -ne 1) { throw 'The upgraded database cannot delete an empty batch with service permissions.' }
    [void](Sql-Value "INSERT dbo.LabelData(ProductCode,ProductEKN,ProductCategory,cached_utc) VALUES(N'040087',N'040087',N'CI Article',SYSUTCDATETIME());")
    $batchRequest = @{kind='AddLocalBatch';productEkn='040087';batchNumber='90123';batchDate='2026-12-07'}
    foreach ($attempt in 1..2) {
        $rejected = Invoke-EquipmentRequest $batchRequest -ExpectRejected
        if ($rejected.message -notlike '*Выбрать из 1С*' -or
            (Sql-Value "SELECT COUNT(*) FROM marking.batches WHERE product_ekn=N'040087' AND batch_number=90123") -ne 0) {
            throw 'Legacy batch creation must be rejected without writing any rows.'
        }
    }
    $savedId = Sql-Value "INSERT marking.batches(product_ekn,product_code,batch_number,batch_date,recorded_utc) OUTPUT inserted.id VALUES(N'040087',N'040087',90123,'2026-12-07',SYSUTCDATETIME());"
    foreach ($attempt in 1..2) {
        $rows = (Invoke-EquipmentRequest @{kind='ListLocalBatches';offset=0;pageSize=100;batchId=$savedId}).batches.rows
        $matchesById = @($rows | Where-Object { $_.productEkn -eq '040087' -and $_.batchNumber -eq 90123 })
        if ($matchesById.Count -ne 1 -or $matchesById[0].id -ne $savedId) { throw 'Saved batch missing or duplicated.' }
    }
    $activeSettings = Get-ItemPropertyValue -Path $configurationKey -Name Active
    if ([Convert]::ToBase64String($activeSettings) -cne [Convert]::ToBase64String($protectedSettings)) {
        throw 'Upgrade changed the protected station settings.'
    }
    if ((Get-FileHash $serviceExe).Hash -cne (Get-FileHash $releaseExe).Hash) { throw 'Upgrade did not replace the old service binary.' }
    if (Get-ChildItem -LiteralPath $application -Recurse -File | Where-Object Extension -in '.md','.cmd','.ps1','.pdb','.scl') {
        throw 'Upgrade left old packaged documentation or scripts.'
    }

    $report = [ordered]@{
        Passed=$true; InstallerCommit=$env:GITHUB_SHA; AppCommit=$env:APP_COMMIT;
        Hash=(Get-FileHash -LiteralPath $Msi -Algorithm SHA256).Hash.ToLowerInvariant();
        SQL=$instance; Cases=@('Windows script execution blocked', 'existing Windows-authenticated SQL Express',
            'database setup and limited service role without SQL restart', 'automatic Windows service startup and SQL dependency',
            'published application bytes', 'runtime-only payload and fonts', 'running and stopped service repair',
            'native restart without PowerShell', 'independent local schema diagnostics and rejected remote login',
            'uninstall retains SQL, configuration and shared templates', 'redacted settings in the registry', 'automatic QR roll export and batch reconciliation without remote marking', 'local application time in ProduceDate', 'upgrade from the previous MSI with an older local schema and protected settings', 'restored empty batch deletion with service permissions', 'legacy batch creation rejected and saved batch identity preserved')
    }
    $report | ConvertTo-Json | Set-Content -LiteralPath "$Msi.test.json"
} finally {
    if ($null -eq $previousPolicy) {
        Remove-ItemProperty -Path $policy -Name EnableScripts -ErrorAction SilentlyContinue
    } else {
        Set-ItemProperty -Path $policy -Name EnableScripts -Value $previousPolicy
    }
    if (!$hadPolicy) { Remove-Item -LiteralPath $policy -ErrorAction SilentlyContinue }
}
