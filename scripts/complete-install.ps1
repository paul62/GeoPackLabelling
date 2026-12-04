#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Prepare','Install','Recover','Remove')][string]$Action,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [string]$SqlMediaPath='',
    [switch]$ExistingSqlOnly,
    [ValidatePattern('^[A-Za-z0-9_.-]{1,64}$')][string]$StationId='bench-01',
    [switch]$AcceptSqlLicense
)
$ErrorActionPreference='Stop'
$serviceName='PackLabelling.Equipment'
$root=[IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
if($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64'){throw 'Use Windows x64 and 64-bit Windows PowerShell.'}
# NSIS extracts a 32-bit System.dll plugin into its working directory. Keep it
# out of the reference search path of Windows PowerShell's Add-Type compiler.
[Environment]::CurrentDirectory=$PSHOME
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator privileges are required.'}
if($root.StartsWith('\\') -or $root -eq [IO.Path]::GetPathRoot($root).TrimEnd('\') -or $root.Contains('"')){throw 'Choose a local application directory.'}
$hash=[Security.Cryptography.SHA256]::Create()
try{$key=([BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToUpperInvariant())))).Replace('-','').Substring(0,16)}finally{$hash.Dispose()}
function Protect-Directory([string]$Directory){
    New-Item -ItemType Directory -Force -Path $Directory|Out-Null
    if((Get-Item -LiteralPath $Directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Installer storage cannot be a reparse point.'}
    $acl=New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){
        $identity=[Security.Principal.SecurityIdentifier]::new($sid)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity,'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
    }
    [IO.Directory]::SetAccessControl($Directory,$acl)
}
$stateBase=Join-Path $env:ProgramData 'PackLabelling/Installer'
Protect-Directory $stateBase
$work=Join-Path $stateBase $key;Protect-Directory $work
$stateFile=Join-Path $work 'state.json'
$log=Join-Path $work ($Action+'-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'.log')
Start-Transcript -LiteralPath $log -Force|Out-Null
function Read-State {if(Test-Path -LiteralPath $stateFile){return Get-Content -LiteralPath $stateFile -Raw|ConvertFrom-Json};return $null}
function Write-State($Value){[IO.File]::WriteAllText($stateFile,($Value|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))}
function Get-AppService {
    $s=Get-CimInstance Win32_Service -Filter "Name='PackLabelling.Equipment'" -ErrorAction Stop
    if($s){
        $expected='"'+(Join-Path $root 'Service/PackLabelling.Service.exe')+'"'
        if(!$s.PathName.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase)){throw 'The registered equipment service belongs to another directory.'}
    }
    return $s
}
function Read-PipeSnapshot([string]$PipeName){
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$PipeName,[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(5000)
        $id=[guid]::NewGuid().ToString();$bytes=[Text.Encoding]::UTF8.GetBytes((@{id=$id;kind='Snapshot'}|ConvertTo-Json -Compress))
        $prefix=[BitConverter]::GetBytes([int]$bytes.Length)
        $pipe.Write($prefix,0,4);$pipe.Write($bytes,0,$bytes.Length);$pipe.Flush()
        function Read-FrameBytes([int]$Count){
            $buffer=New-Object byte[] $Count;$offset=0
            while($offset -lt $Count){$task=$pipe.ReadAsync($buffer,$offset,$Count-$offset);if(!$task.Wait(5000)){throw 'Equipment IPC timed out.'};$n=$task.Result;if($n -eq 0){throw 'Equipment IPC disconnected.'};$offset+=$n}
            return ,$buffer
        }
        $length=[BitConverter]::ToInt32((Read-FrameBytes 4),0)
        if($length -lt 1 -or $length -gt 8388608){throw 'Invalid equipment IPC frame.'}
        $reply=[Text.Encoding]::UTF8.GetString((Read-FrameBytes $length))|ConvertFrom-Json
        if($reply.id -ne $id -or !$reply.accepted){throw 'Equipment snapshot was not accepted.'}
        return $reply.snapshot
    } finally {$pipe.Dispose()}
}
function Get-LocalConfiguration {
    $p=Join-Path $root 'Service/LocalConfig/appsettings.Local.json'
    if(Test-Path -LiteralPath $p){return Get-Content -LiteralPath $p -Raw|ConvertFrom-Json}
    $p=Join-Path $root 'Service/appsettings.json'
    if(Test-Path -LiteralPath $p){return Get-Content -LiteralPath $p -Raw|ConvertFrom-Json}
    return $null
}
function Get-ConfiguredPipe {
    $name=Get-ItemPropertyValue -Path 'HKLM:\SOFTWARE\PackLabelling' -Name PipeName -ErrorAction SilentlyContinue
    if(!$name){$name=(Get-LocalConfiguration).PipeName}
    if(!$name){$name='PackLabelling.Equipment'}
    return $name
}
function Assert-IdleService($Service){
    if($Service -and $Service.State -eq 'Running'){
        $snapshot=Read-PipeSnapshot (Get-ConfiguredPipe)
        if($snapshot.running -or ($snapshot.markers|Where-Object {$_.busy -or $_.canApply}) -or ($snapshot.marking -and (!$snapshot.marking.rollCanChange -or !$snapshot.marking.palletCanChange))){throw 'Pause marking and finish or reconcile all pending printed products before installation.'}
    }
}
function Stop-AppService {
    $s=Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if($s -and $s.Status -ne 'Stopped'){Stop-Service -Name $serviceName -ErrorAction Stop;$s.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(40))}
}
function Invoke-Sc([string[]]$Arguments){& sc.exe @Arguments|Write-Host;if($LASTEXITCODE -ne 0){throw ('Service registration failed: '+$LASTEXITCODE)}}
function Assert-Payload {
    $manifest=Join-Path $root 'SHA256SUMS.txt'
    foreach($line in Get-Content -LiteralPath $manifest){
        $parts=$line -split '  ',2
        if($parts.Count -ne 2 -or $parts[0] -notmatch '^[a-f0-9]{64}$' -or $parts[1] -match '(^[/\\]|(^|[/\\])\.\.([/\\]|$)|:)'){throw 'Invalid application manifest.'}
        if($parts[1] -match '(^|/)LocalConfig/'){throw 'A package must not contain live credentials.'}
        $path=Join-Path $root $parts[1]
        if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]){throw ('Damaged package file: '+$parts[1])}
    }
}
$exitCode=0
try {
    if($Action -eq 'Prepare'){
        if($ExistingSqlOnly -and !(Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue)){
            throw 'SQL Server Express instance PACKLABELLING was not found. Install SQL Express separately before running this setup.'
        }
        $s=Get-AppService
        Assert-IdleService $s
        foreach($process in Get-Process -Name 'PackLabelling.WinForms','PackLabelling.Service' -ErrorAction SilentlyContinue){
            if($process.Path -and $process.Path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){
                if($process.ProcessName -eq 'PackLabelling.WinForms'){throw 'Close the PackLabelling operator window before installation.'}
                if(!$s -or $s.State -ne 'Running'){throw 'Close the manually started equipment process before installation.'}
            }
        }
        $config=Get-LocalConfiguration
        $station=$StationId.ToLowerInvariant()
        $registered=[bool](Get-ItemPropertyValue -Path 'HKLM:\SOFTWARE\PackLabelling\Configuration' -Name Active -ErrorAction SilentlyContinue)
        $hasLocalConfig=(Test-Path -LiteralPath (Join-Path $root 'Service/LocalConfig/appsettings.Local.json')) -and
            ![string]::IsNullOrWhiteSpace($config.LocalSqlConnectionString)
        if($hasLocalConfig -and $config.StationId){$station=$config.StationId}
        elseif($registered){
            $savedStation=Get-ItemPropertyValue -Path 'HKLM:\SOFTWARE\PackLabelling' -Name StationId -ErrorAction SilentlyContinue
            if($savedStation){$station=$savedStation}
        }
        if($station -cnotmatch '^[a-z0-9_.-]{1,64}$'){throw 'Invalid station identifier.'}
        $backup=''
        if(Test-Path (Join-Path $root 'Service/PackLabelling.Service.exe')){
            $backup=Join-Path $work ('backup-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fffffff'))
            Protect-Directory $backup
        } elseif(Test-Path $root){
            $preserved=(Join-Path $root 'Service/LocalConfig')+'\'
            $unknown=Get-ChildItem -LiteralPath $root -File -Recurse -Force|Where-Object {!$_.FullName.StartsWith($preserved,[StringComparison]::OrdinalIgnoreCase) -and $_.FullName -ne (Join-Path $root 'Uninstall.exe')}
            if($unknown -and !(Test-Path (Join-Path $work 'installed.json'))){throw 'Choose an empty folder or the existing PackLabelling installation.'}
        }
        $state=[ordered]@{InstallDirectory=$root;StationId=$station;HadService=[bool]$s;WasRunning=[bool]($s -and $s.State -eq 'Running');HadRegisteredSettings=$registered;HadLocalConfig=$hasLocalConfig;Backup=$backup;BackupComplete=$false;Completed=$false}
        Write-State $state
        try {
            Stop-AppService
            if($backup){
                Copy-Item -LiteralPath $root -Destination (Join-Path $backup 'application') -Recurse -Force
                $state.BackupComplete=$true;Write-State $state
            }
        } catch {if($state.WasRunning){Start-Service -Name $serviceName};throw}
        Write-Host 'Preparation complete. Existing configuration, archive and database will be preserved.'
    } elseif($Action -eq 'Install'){
        if(!$ExistingSqlOnly -and !$AcceptSqlLicense){throw 'Accept the Microsoft SQL Server license terms in the setup wizard.'}
        $state=Read-State
        if(!$state -or $state.InstallDirectory -ne $root){throw 'Preparation receipt is missing.'}
        Assert-Payload
        $reboot=$false
        if($ExistingSqlOnly -and !(Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue)){
            throw 'Install SQL Server Express (named instance PACKLABELLING) separately before PackLabelling.'
        }
        $sqlService=Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue
        $useExistingConfiguration=$state.HadRegisteredSettings -or ($state.HadLocalConfig -and ($state.HadService -or $sqlService))
        if(!$ExistingSqlOnly -and !$useExistingConfiguration -and !$sqlService){
            $mediaInfo=Get-Content -LiteralPath (Join-Path $root 'installer-media.json') -Raw|ConvertFrom-Json
            if(!$SqlMediaPath -or !(Test-Path -LiteralPath $SqlMediaPath)){throw 'Embedded SQL Server media is missing.'}
            if((Get-FileHash -LiteralPath $SqlMediaPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $mediaInfo.SqlSha256){throw 'Embedded SQL Server media checksum mismatch.'}
            $signature=Get-AuthenticodeSignature -LiteralPath $SqlMediaPath
            if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation'){throw 'SQL media must be signed by Microsoft.'}
            $sqlWork=Join-Path $stateBase 'SqlMedia';Protect-Directory $sqlWork
            $p=Start-Process -FilePath $SqlMediaPath -ArgumentList @('/q',('/x:"'+$sqlWork+'"')) -NoNewWindow -Wait -PassThru
            if($p.ExitCode -ne 0){throw ('SQL media extraction failed: '+$p.ExitCode)}
            $result=& (Join-Path $root 'scripts/install-sql-express.ps1') -SetupPath (Join-Path $sqlWork 'setup.exe') -Offline -AllowRestartRequired
            $reboot=@($result) -contains 3010
            if($reboot){Write-Host 'SQL Server requires a restart. Restart Windows and run this same installer again.';Stop-Transcript|Out-Null;exit 3011}
        }
        if(!$useExistingConfiguration){
            $sqlService=Get-Service 'MSSQL$PACKLABELLING' -ErrorAction Stop
            if($sqlService.Status -ne 'Running'){
                Start-Service -Name $sqlService.Name
                $sqlService.WaitForStatus('Running',[TimeSpan]::FromSeconds(50))
            }
            & (Join-Path $root 'scripts/setup-local-db.ps1') -StationId $state.StationId -EnableSqlAuthentication
        }
        & (Join-Path $root 'scripts/install-label-fonts.ps1') -SourceDirectory (Join-Path $root 'Fonts')
        $exe=Join-Path $root 'Service/PackLabelling.Service.exe'
        $s=Get-AppService
        if(!$s){
            $configName=if(Test-Path (Join-Path $root 'Service/LocalConfig/appsettings.Local.json')){'LocalConfig\appsettings.Local.json'}else{'appsettings.json'}
            & (Join-Path $root 'scripts/install-service.ps1') -ExecutablePath $exe -ConfigName $configName
        }
        else {
            # The service path is unchanged. Keep its account, arguments, dependencies and start mode.
            if(!$state.HadService){throw 'The equipment service was registered during setup.'}
        }
        if(!$state.HadService -or $state.WasRunning){
            Start-Service -Name $serviceName
            (Get-Service $serviceName).WaitForStatus('Running',[TimeSpan]::FromSeconds(40))
            $pipeName=Get-ConfiguredPipe
            $deadline=[DateTime]::UtcNow.AddSeconds(45)
            do {
                try{$snapshot=Read-PipeSnapshot $pipeName}catch{if([DateTime]::UtcNow -ge $deadline){throw};$snapshot=$null}
                if($snapshot -and $snapshot.databaseConnected){break}
                if([DateTime]::UtcNow -ge $deadline){throw 'The service did not connect to the local SQL database.'}
                Start-Sleep -Milliseconds 500
            }while($true)
            if(!$useExistingConfiguration -and $snapshot.running){throw 'A new station started automatic marking before configuration.'}
        }
        New-Item -Path 'HKLM:\SOFTWARE\PackLabelling' -Force|Out-Null
        New-ItemProperty -Path 'HKLM:\SOFTWARE\PackLabelling' -Name StationId -Value $state.StationId -PropertyType String -Force|Out-Null
        $state.Completed=$true;Write-State $state
        [IO.File]::WriteAllText((Join-Path $work 'installed.json'),([ordered]@{Status='Succeeded';Commit=(Get-Content (Join-Path $root 'build-info.json') -Raw|ConvertFrom-Json).Commit;StationId=$state.StationId;RebootRequired=$reboot;Config=(Join-Path $root 'Service/LocalConfig/appsettings.Local.json')}|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
        Write-Host 'PASS: application, existing SQL Server Express database, restricted SQL login, equipment service and IPC are ready.'
        if($reboot){$exitCode=3010}
    } elseif($Action -eq 'Recover'){
        $state=Read-State
        if($state -and !$state.Completed){
            Stop-AppService
            if($state.BackupComplete -and (Test-Path (Join-Path $state.Backup 'application'))){
                Get-ChildItem -LiteralPath (Join-Path $state.Backup 'application') -Force|Copy-Item -Destination $root -Recurse -Force
            } elseif(!$state.HadService -and (Get-AppService)) {Invoke-Sc @('delete',$serviceName)}
            if($state.WasRunning){Start-Service -Name $serviceName}
            Write-Host 'Application recovery completed. SQL instance, database and protected configuration were preserved.'
        }
    } elseif($Action -eq 'Remove'){
        $s=Get-AppService;Assert-IdleService $s
        if(Get-Process -Name 'PackLabelling.WinForms' -ErrorAction SilentlyContinue|Where-Object {$_.Path -and $_.Path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)}){throw 'Close the operator window before removing the program.'}
        Stop-AppService
        if($s){Invoke-Sc @('delete',$serviceName)}
        $manifest=Join-Path $root 'SHA256SUMS.txt'
        $files=@()
        foreach($line in Get-Content -LiteralPath $manifest){
            $parts=$line -split '  ',2
            if($parts.Count -ne 2 -or $parts[1] -match '(^[/\\]|(^|[/\\])\.\.([/\\]|$)|:|(^|/)LocalConfig/)'){throw 'Invalid uninstall manifest.'}
            $files+=Join-Path $root $parts[1]
        }
        foreach($file in $files){if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file -Force}}
        Remove-Item -LiteralPath $manifest -Force
        Get-ChildItem -LiteralPath $root -Directory -Recurse|Sort-Object {$_.FullName.Length} -Descending|ForEach-Object {if(!(Get-ChildItem -LiteralPath $_.FullName -Force|Select-Object -First 1)){Remove-Item -LiteralPath $_.FullName}}
        Write-Host 'Program removed. SQL Server Express, all databases, LocalConfig, SQL passwords were retained.'
    }
} catch {
    Write-Error $_ -ErrorAction Continue
    Write-Host ('Setup failed. Administrator log: '+$log)
    $exitCode=1
} finally {Stop-Transcript|Out-Null}
exit $exitCode

