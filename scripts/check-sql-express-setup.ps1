#requires -Version 5.1
# Run only on an isolated Windows bench with the dedicated Express instance installed.
[CmdletBinding()]
param([ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$InstanceName='PACKLABELLING')
$ErrorActionPreference='Stop'
if($env:OS -ne 'Windows_NT'){throw 'Use an isolated Windows Express test machine.'}
Add-Type -AssemblyName System.Data
$directory=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-express-check-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $directory|Out-Null
$source=Join-Path $directory 'source.json'
[IO.File]::WriteAllText($source,'{"Simulation":true,"StationId":"before","LocalSqlConnectionString":"","Plcs":[{"Id":"preserve"}]}')
$destination=Join-Path $directory 'LocalConfig/appsettings.Local.json'
# Unique isolated names avoid modifying an earlier test's database. No DROP is performed.
$suffix=[guid]::NewGuid().ToString('N').Substring(0,8)
$db='packlabelling_setup_'+$suffix;$login='packlabelling_test_'+$suffix
$appText='CI_Test;O''Brian"X_2026_secure!';$app=ConvertTo-SecureString $appText -AsPlainText -Force
$parameters=@{InstanceName=$InstanceName;Database=$db;AppUser=$login;StationId='setup-check-01';SourceConfig=$source;DestinationConfig=$destination;AppPassword=$app;EnableSqlAuthentication=$true}
& (Join-Path $PSScriptRoot 'setup-local-db.ps1') @parameters
$config=Get-Content -LiteralPath $destination -Raw|ConvertFrom-Json
$connection=[Data.SqlClient.SqlConnectionStringBuilder]::new($config.LocalSqlConnectionString)
if($connection['Password'] -cne $appText -or !$config.Simulation -or $config.Plcs[0].Id -ne 'preserve'){throw 'Password or hardware config changed.'}
function Invoke-App([string]$Sql) {
    $c=[Data.SqlClient.SqlConnection]::new($connection.ConnectionString)
    try {$c.Open();$q=$c.CreateCommand();$q.CommandText=$Sql;try{return $q.ExecuteScalar()}finally{$q.Dispose()}}finally{$c.Dispose()}
}
$before=Invoke-App "INSERT marking.requests(request_key,stage,updated_utc) VALUES(N'setup-check',0,SYSUTCDATETIME()); SELECT NEXT VALUE FOR marking.job_sequence;"
$parameters.Remove('AppPassword');$parameters.SourceConfig=$destination
& (Join-Path $PSScriptRoot 'setup-local-db.ps1') @parameters
$after=Invoke-App "IF (SELECT COUNT(*) FROM marking.requests WHERE request_key=N'setup-check')<>1 THROW 51000,'Repeat removed data.',1; SELECT NEXT VALUE FOR marking.job_sequence;"
if($after -le $before){throw 'Repeat reset sequence.'}
$credential=Get-Content -LiteralPath (Join-Path (Split-Path -Parent $destination) 'database-credentials.json') -Raw|ConvertFrom-Json
if($credential.Password -cne $appText){throw 'Repeat regenerated password.'}
$parameters.StationId='different-station';$rejected=$false
try {& (Join-Path $PSScriptRoot 'setup-local-db.ps1') @parameters}catch{if($_.Exception.Message -notlike '*StationId*'){throw};$rejected=$true}
if(!$rejected){throw 'Setup accepted station reassignment.'}
$parameters.StationId='setup-check-01';$parameters.AppPassword=ConvertTo-SecureString 'Wrong_application_password_2026!' -AsPlainText -Force
$rejected=$false
try {& (Join-Path $PSScriptRoot 'setup-local-db.ps1') @parameters}catch{$rejected=$true}
if(!$rejected){throw 'Setup accepted the wrong existing login password.'}
# Last failed attempt may leave a pending file, but must never replace working config.
$preserved=Get-Content -LiteralPath $destination -Raw|ConvertFrom-Json
if(([Data.SqlClient.SqlConnectionStringBuilder]::new($preserved.LocalSqlConnectionString)).Password -cne $appText){throw 'Failed setup replaced working credentials.'}
Write-Host ('PASS: real Express setup, password quoting, repeat preserves history/sequence/password, StationId rejection, wrong password leaves live config intact. Isolated DB: '+$db)
Write-Host ('Protected test config kept at '+$destination+'. Remove the test DB/login/config manually after inspection.')
