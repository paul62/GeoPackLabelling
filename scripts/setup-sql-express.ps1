#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$InstanceName='PACKLABELLING',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,63}$')][string]$Database='PackLabelling',
    [ValidatePattern('^[a-z][a-z0-9_]{0,63}$')][string]$AppUser='packlabelling_service',
    [ValidatePattern('^[a-z0-9_.-]{1,64}$')][string]$StationId='bench-01',
    [Security.SecureString]$AppPassword,
    [switch]$EnableSqlAuthentication
)
$ErrorActionPreference='Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run on Windows as a local SQL Server sysadmin.' }
Add-Type -AssemblyName System.Data
$server='.\'+$InstanceName
$adminBuilder=[Data.SqlClient.SqlConnectionStringBuilder]::new()
$adminBuilder['Data Source']=$server; $adminBuilder['Initial Catalog']='master'; $adminBuilder['Integrated Security']=$true
$adminBuilder['Encrypt']=$true; $adminBuilder['TrustServerCertificate']=$true; $adminBuilder['Connect Timeout']=5
function Invoke-LocalSql([string]$Connection,[string]$Sql,[hashtable]$Parameters=@{}) {
    $c=[Data.SqlClient.SqlConnection]::new($Connection);$q=$null;$reader=$null
    try {
        $c.Open();$q=$c.CreateCommand();$q.CommandTimeout=60;$q.CommandText=$Sql
        foreach($key in $Parameters.Keys){[void]$q.Parameters.AddWithValue('@'+$key,$Parameters[$key])}
        $table=[Data.DataTable]::new();$reader=$q.ExecuteReader()
        while($reader.FieldCount -eq 0 -and $reader.NextResult()){}
        if($reader.FieldCount -gt 0){$table.Load($reader)}
        return ,$table
    } finally {if($reader){$reader.Dispose()};if($q){$q.Dispose()};$c.Dispose()}
}

$info=Invoke-LocalSql $adminBuilder.ConnectionString "SELECT CAST(SERVERPROPERTY('EngineEdition') AS int) AS Edition,CAST(SERVERPROPERTY('ProductMajorVersion') AS int) AS Major,CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int) AS WindowsOnly"
if($info.Rows[0].Edition -ne 4 -or $info.Rows[0].Major -notin @(16,17)) { throw 'Use SQL Server Express 2022 or 2025, not LocalDB/Developer/Standard.' }
if($info.Rows[0].WindowsOnly -eq 1) {
    if(!$EnableSqlAuthentication) { throw 'Mixed authentication is required. For this dedicated instance rerun with -EnableSqlAuthentication; SQL service will restart.' }
    if($InstanceName -ne 'PACKLABELLING') { throw 'Automatic authentication change is limited to the dedicated PACKLABELLING instance.' }
    if((Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue).Status -eq 'Running') { throw 'Stop PackLabelling.Equipment before changing SQL authentication.' }
    [void](Invoke-LocalSql $adminBuilder.ConnectionString "EXEC master.dbo.xp_instance_regwrite N'HKEY_LOCAL_MACHINE',N'Software\Microsoft\MSSQLServer\MSSQLServer',N'LoginMode',N'REG_DWORD',2")
    Restart-Service -Name ('MSSQL$'+$InstanceName) -Force
    $deadline=[DateTime]::UtcNow.AddSeconds(60)
    do {
        try {$info=Invoke-LocalSql $adminBuilder.ConnectionString "SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int) AS WindowsOnly";break}
        catch {if([DateTime]::UtcNow -ge $deadline){throw};Start-Sleep -Seconds 1}
    } while($true)
    if($info.Rows[0].WindowsOnly -ne 0) {throw 'SQL authentication was not enabled.'}
}
# No password goes into a command line, SQL source file or repository.
if(!$AppPassword) {throw 'Supply a SecureString password; setup-local-db.ps1 generates and preserves it automatically.'}
$ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($AppPassword)
try {$plain=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)} finally {[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)}
if($plain.Length -lt 20) {throw 'Use an application password of at least 20 characters.'}
try {
    $sql=@'
SET NOCOUNT ON; SET XACT_ABORT ON;
DECLARE @ddl nvarchar(max);
IF DB_ID(@db) IS NULL
BEGIN
 SET @ddl=N'CREATE DATABASE '+QUOTENAME(@db); EXEC(@ddl);
 SET @ddl=N'ALTER DATABASE '+QUOTENAME(@db)+N' SET RECOVERY SIMPLE'; EXEC(@ddl);
END;
IF EXISTS(SELECT 1 FROM sys.databases WHERE name=@db AND owner_sid=SUSER_SID(@login)) THROW 51000,'Application login must not own the database.',1;
IF EXISTS(SELECT 1 FROM sys.databases WHERE name=@db AND (state<>0 OR is_read_only=1)) THROW 51000,'Local database is not writable/online.',1;
SET @ddl=N'ALTER DATABASE '+QUOTENAME(@db)+N' SET DELAYED_DURABILITY=DISABLED'; EXEC(@ddl);
IF EXISTS(SELECT 1 FROM sys.server_principals WHERE name=@login AND type<>'S') THROW 51000,'A different principal already uses the application login name.',1;
IF IS_SRVROLEMEMBER(N'sysadmin',@login)=1 THROW 51000,'The application login must not be sysadmin.',1;
IF EXISTS(SELECT 1 FROM sys.server_role_members rm JOIN sys.server_principals p ON rm.member_principal_id=p.principal_id WHERE p.name=@login) THROW 51000,'Application login has unexpected server roles.',1;
IF SUSER_ID(@login) IS NULL
BEGIN
 SET @ddl=N'CREATE LOGIN '+QUOTENAME(@login)+N' WITH PASSWORD=N'''+REPLACE(@pwd,'''','''''')+N''',CHECK_POLICY=ON,CHECK_EXPIRATION=OFF,DEFAULT_DATABASE='+QUOTENAME(@db);
 EXEC(@ddl);
END
ELSE
BEGIN
 IF LOGINPROPERTY(@login,'IsLocked')=1 THROW 51000,'Application login is locked; ask the administrator to unlock it.',1;
 -- Existing password is preserved. A wrong supplied password fails the final connection check.
 IF EXISTS(SELECT 1 FROM sys.server_principals WHERE name=@login AND is_disabled=1) THROW 51000,'Application login is disabled.',1;
END;
'@
    [void](Invoke-LocalSql $adminBuilder.ConnectionString $sql @{db=$Database;login=$AppUser;pwd=$plain})
    $dbBuilder=[Data.SqlClient.SqlConnectionStringBuilder]::new($adminBuilder.ConnectionString);$dbBuilder['Initial Catalog']=$Database
    $schema=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'sql/009-mssql-local.sql'))
    [void](Invoke-LocalSql $dbBuilder.ConnectionString $schema)
    $bind=@'
SET XACT_ABORT ON;
DECLARE @ddl nvarchar(max);
BEGIN TRANSACTION;
IF EXISTS(SELECT 1 FROM marking.station_settings WITH(UPDLOCK,HOLDLOCK) WHERE id=1 AND (station_id<>@station OR schema_version<>1)) THROW 51000,'StationId differs; database reassignment is forbidden.',1;
IF NOT EXISTS(SELECT 1 FROM marking.station_settings WITH(UPDLOCK,HOLDLOCK) WHERE id=1)
 INSERT marking.station_settings(id,station_id,schema_version) VALUES(1,@station,1);
IF DATABASE_PRINCIPAL_ID(@login) IS NULL
BEGIN
 SET @ddl=N'CREATE USER '+QUOTENAME(@login)+N' FOR LOGIN '+QUOTENAME(@login); EXEC(@ddl);
END;
IF EXISTS(SELECT 1 FROM sys.database_principals WHERE name=@login AND sid<>SUSER_SID(@login)) THROW 51000,'Existing user maps to a different login.',1;
IF EXISTS(SELECT 1 FROM sys.database_role_members rm JOIN sys.database_principals p ON rm.member_principal_id=p.principal_id JOIN sys.database_principals r ON r.principal_id=rm.role_principal_id WHERE p.name=@login AND r.name<>N'packlabelling_runtime') THROW 51000,'Application user has unexpected database roles.',1;
SET @ddl=N'ALTER ROLE packlabelling_runtime ADD MEMBER '+QUOTENAME(@login); EXEC(@ddl);
COMMIT;
'@
    [void](Invoke-LocalSql $dbBuilder.ConnectionString $bind @{station=$StationId;login=$AppUser})
    $appBuilder=[Data.SqlClient.SqlConnectionStringBuilder]::new()
    $appBuilder['Data Source']=$server;$appBuilder['Initial Catalog']=$Database;$appBuilder['User ID']=$AppUser;$appBuilder['Password']=$plain
    $appBuilder['Encrypt']=$true;$appBuilder['TrustServerCertificate']=$true;$appBuilder['Persist Security Info']=$false;$appBuilder['Connect Timeout']=3
    $verify=Invoke-LocalSql $appBuilder.ConnectionString @'
SELECT IS_SRVROLEMEMBER('sysadmin') AS IsAdmin,IS_MEMBER('db_owner') AS IsOwner,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','INSERT') AS CanInsert,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','UPDATE') AS CanUpdate,
 HAS_PERMS_BY_NAME('marking.print_artifacts','OBJECT','UPDATE') AS CanReplace,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','DELETE') AS CanDelete,
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE') AS CanDdl;
'@
    $v=$verify.Rows[0]
    if($v.IsAdmin -ne 0 -or $v.IsOwner -ne 0 -or $v.CanInsert -ne 1 -or $v.CanUpdate -ne 1 -or $v.CanReplace -ne 0 -or $v.CanDelete -ne 0 -or $v.CanDdl -ne 0) {throw 'Application permissions are not the expected limited permissions.'}
    $env:PACKLABELLING_LOCAL_SQL_CONNECTION=$appBuilder.ConnectionString
    Write-Host ('PASS: local Express schema and limited login '+$AppUser+' verified; history and sequence preserved.')
} finally {$plain=$null}
