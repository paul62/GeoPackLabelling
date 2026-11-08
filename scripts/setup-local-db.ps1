#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$InstanceName='PACKLABELLING',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,63}$')][string]$Database='PackLabelling',
    [ValidatePattern('^[a-z][a-z0-9_]{0,63}$')][string]$AppUser='packlabelling_service',
    [ValidatePattern('^[a-z0-9_.-]{1,64}$')][string]$StationId='bench-01',
    [string]$SourceConfig='', [string]$DestinationConfig='',
    [Security.SecureString]$AppPassword,
    [switch]$EnableSqlAuthentication
)
$ErrorActionPreference='Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
if($env:OS -ne 'Windows_NT') {throw 'Run on Windows with an account allowed to administer local SQL Server.'}
if((Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue).Status -eq 'Running'){throw 'Stop PackLabelling.Equipment before database setup.'}
$root=Split-Path -Parent $PSScriptRoot
if(!$DestinationConfig) {$DestinationConfig=Join-Path $root 'Service/LocalConfig/appsettings.Local.json'}
if(!$SourceConfig) {
    $pendingSource=Join-Path (Split-Path -Parent $DestinationConfig) 'appsettings.Pending.json'
    if(Test-Path -LiteralPath $DestinationConfig){$SourceConfig=$DestinationConfig}
    elseif(Test-Path -LiteralPath $pendingSource){$SourceConfig=$pendingSource}
    else{$SourceConfig=Join-Path $root 'Service/appsettings.json'}
}
if(!(Test-Path -LiteralPath $SourceConfig)){throw 'Extract the complete release or pass -SourceConfig.'}
$source=[IO.File]::ReadAllText((Resolve-Path $SourceConfig).Path)|ConvertFrom-Json
if($source.StationId -and (Test-Path -LiteralPath $DestinationConfig) -and $source.StationId -ne $StationId){throw 'Existing configuration has another StationId; pass its permanent id.'}
. (Join-Path $PSScriptRoot 'local-config.ps1')
# Validate and secure target storage before making database changes.
$destination=[IO.Path]::GetFullPath($DestinationConfig)
if((Split-Path -Leaf (Split-Path -Parent $destination)) -ne 'LocalConfig' -or [IO.Path]::GetExtension($destination) -ne '.json' -or $destination.StartsWith('\\')) {throw 'Use a local JSON file inside LocalConfig.'}
Add-Type -AssemblyName System.Data
if(!$AppPassword -and $source.LocalSqlConnectionString) {
    $old=[Data.SqlClient.SqlConnectionStringBuilder]::new([string]$source.LocalSqlConnectionString)
    if($old['Data Source'] -eq ('.\'+$InstanceName) -and $old['Initial Catalog'] -eq $Database -and $old['User ID'] -eq $AppUser -and $old['Password'] -and !$old['Password'].StartsWith('REPLACE')) {
        $AppPassword=ConvertTo-SecureString $old['Password'] -AsPlainText -Force
    }
}
if(!$AppPassword) {
    $bytes=New-Object byte[] 32;$rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    try {$rng.GetBytes($bytes);$generated=[Convert]::ToBase64String($bytes)+'aA1!';$AppPassword=ConvertTo-SecureString $generated -AsPlainText -Force} finally {$rng.Dispose();[Array]::Clear($bytes,0,$bytes.Length);$generated=$null}
}
$ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($AppPassword)
try {$plain=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)} finally {[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)}
$builder=[Data.SqlClient.SqlConnectionStringBuilder]::new()
$builder['Data Source']='.\'+$InstanceName;$builder['Initial Catalog']=$Database;$builder['User ID']=$AppUser;$builder['Password']=$plain
$builder['Encrypt']=$true;$builder['TrustServerCertificate']=$true;$builder['Persist Security Info']=$false;$builder['Connect Timeout']=3
$plain=$null
# Stage in an ACL-protected directory first. A failed setup must not lose a generated password or replace working config.
$pending=Join-Path (Split-Path -Parent $destination) 'appsettings.Pending.json'
if($destination -eq [IO.Path]::GetFullPath($pending)){throw 'Destination cannot be the reserved pending filename.'}
Write-PackLabellingLocalConfig -SourceConfig $SourceConfig -DestinationConfig $pending -StationId $StationId -ConnectionString $builder.ConnectionString
$parameters=@{InstanceName=$InstanceName;Database=$Database;AppUser=$AppUser;StationId=$StationId;AppPassword=$AppPassword;EnableSqlAuthentication=$EnableSqlAuthentication}
& (Join-Path $PSScriptRoot 'setup-sql-express.ps1') @parameters
Write-PackLabellingLocalConfig -SourceConfig $SourceConfig -DestinationConfig $DestinationConfig -StationId $StationId -ConnectionString $env:PACKLABELLING_LOCAL_SQL_CONNECTION
$credentialPath=Join-Path (Split-Path -Parent $destination) 'database-credentials.json'
$credentials=[ordered]@{Server=$builder['Data Source'];Database=$builder['Initial Catalog'];Login=$builder['User ID'];Password=$builder['Password'];StationId=$StationId}
$temporary=Join-Path (Split-Path -Parent $destination) ('credentials-'+[guid]::NewGuid().ToString('N')+'.tmp')
try {
    [IO.File]::WriteAllText($temporary,($credentials|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temporary -Destination $credentialPath -Force
} finally {if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary}}
Remove-Item -LiteralPath $pending
Write-Host ('Server: '+$builder['Data Source']);Write-Host ('Database: '+$Database);Write-Host ('Login: '+$AppUser)
Write-Host ('Password is available to the administrator in: '+$credentialPath)
Write-Host 'Database, article cache, immutable print archive and synchronization queue are ready.'
Write-Host 'Normal startup uses the real SQL database. Configure S7, ERP and printers for this station.'
Write-Host 'No application or equipment service was started.'
