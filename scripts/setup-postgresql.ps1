#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PsqlPath = '',
    [ValidateRange(1,65535)][int]$Port = 5432,
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$AdminUser = 'postgres',
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$Database = 'packlabelling_bench',
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$AppUser = 'packlabelling_bench',
    [ValidatePattern('(?-i)^[a-z0-9_.-]{1,64}$')][string]$StationId = 'bench-01',
    [Security.SecureString]$AdminPassword,
    [Security.SecureString]$AppPassword
)
$ErrorActionPreference = 'Stop'
if ($AppUser -eq $AdminUser -or $AppUser -eq 'postgres' -or $AppUser.StartsWith('pg_')) { throw 'Use a separate application login.' }
if ($Database -in @('postgres','template0','template1')) { throw 'Use a separate application database.' }
$root = Split-Path -Parent $PSScriptRoot
$schemaFile = Join-Path $root 'sql/003-postgresql-local.sql'
if (!(Test-Path $schemaFile)) { throw 'SQL schema is missing. Extract the complete package.' }
if (!$PsqlPath) {
    $command = Get-Command psql -ErrorAction SilentlyContinue
    if ($command) { $PsqlPath = $command.Source }
    elseif ($env:ProgramFiles) {
        $candidates = Get-ChildItem (Join-Path $env:ProgramFiles 'PostgreSQL/*/bin/psql.exe') -ErrorAction SilentlyContinue |
            Where-Object { $_.Directory.Parent.Name -match '^\d+$' } |
            Sort-Object { [int]$_.Directory.Parent.Name } -Descending
        if ($candidates) { $PsqlPath = $candidates[0].FullName }
    }
}
if (!$PsqlPath -or !(Test-Path $PsqlPath)) { throw 'Install PostgreSQL 16+ with Command Line Tools, or pass -PsqlPath.' }
$PsqlPath = (Resolve-Path $PsqlPath).Path
if (!$AdminPassword) { $AdminPassword = Read-Host 'PostgreSQL administrator password' -AsSecureString }
if (!$AppPassword) {
    $AppPassword = Read-Host 'Application password (new login, or its existing password)' -AsSecureString
    $repeat = Read-Host 'Repeat application password' -AsSecureString
    if ([Net.NetworkCredential]::new('', $AppPassword).Password -cne [Net.NetworkCredential]::new('', $repeat).Password) { throw 'Passwords differ.' }
}
if ($AppPassword.Length -lt 12) { throw 'Use at least 12 characters for the application password.' }

function Invoke-LocalPsql {
    param([string]$Login, [string]$Db, [Security.SecureString]$Password, [string]$Sql, [switch]$WithAppPassword)
    # Credentials travel only in the child process environment, never in arguments or files.
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $PsqlPath
    $psi.Arguments = "--host 127.0.0.1 --port $Port --username $Login --dbname $Db -X -w -q -A -t --set ON_ERROR_STOP=1 --set VERBOSITY=terse --file -"
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
    $psi.EnvironmentVariables['PGPASSWORD'] = [Net.NetworkCredential]::new('', $Password).Password
    $psi.EnvironmentVariables['PGCLIENTENCODING'] = 'UTF8'
    $psi.EnvironmentVariables['PGCONNECT_TIMEOUT'] = '5'
    $psi.EnvironmentVariables['PGOPTIONS'] = '-c synchronous_commit=on'
    if ($WithAppPassword) { $psi.EnvironmentVariables['PACKLABELLING_SETUP_APP_PASSWORD'] = [Net.NetworkCredential]::new('', $AppPassword).Password }
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $psi
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        # ASCII SQL only; the schema and validated identifiers contain no non-ASCII data.
        $process.StandardInput.WriteLine($Sql)
        $process.StandardInput.Close()
        if (!$process.WaitForExit(60000)) { $process.Kill(); throw 'PostgreSQL setup timed out.' }
        $result = $stdout.GetAwaiter().GetResult().Trim()
        $errors = $stderr.GetAwaiter().GetResult().Trim()
        if ($process.ExitCode -ne 0) {
            if ($WithAppPassword) { throw 'Login creation failed. Check the PostgreSQL administrator permissions and server log.' }
            throw "PostgreSQL operation failed: $errors"
        }
        return $result
    } finally {
        $psi.EnvironmentVariables.Remove('PGPASSWORD')
        $psi.EnvironmentVariables.Remove('PACKLABELLING_SETUP_APP_PASSWORD')
        $process.Dispose()
    }
}

$server = Invoke-LocalPsql $AdminUser 'postgres' $AdminPassword @'
SELECT CASE WHEN current_setting('server_version_num')::integer >= 160000
 AND current_setting('fsync')='on' AND current_setting('full_page_writes')='on'
 AND NOT pg_is_in_recovery() THEN 'ready' ELSE 'unsafe' END;
'@
if ($server -ne 'ready') { throw 'Require PostgreSQL 16+, primary server, fsync=on and full_page_writes=on.' }
$roleState = Invoke-LocalPsql $AdminUser 'postgres' $AdminPassword @"
SELECT CASE WHEN rolcanlogin AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
 AND NOT EXISTS(SELECT 1 FROM pg_auth_members WHERE member=r.oid) THEN 'ready' ELSE 'unsafe' END
FROM pg_roles r WHERE rolname='$AppUser';
"@
if ($roleState -eq 'unsafe') { throw 'Existing application login is privileged or belongs to other roles. Choose a dedicated login.' }
if (!$roleState) {
    Invoke-LocalPsql $AdminUser 'postgres' $AdminPassword @"
\getenv app_password PACKLABELLING_SETUP_APP_PASSWORD
SET password_encryption='scram-sha-256';
SELECT format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L', '$AppUser', :'app_password')
\gexec
"@ -WithAppPassword | Out-Null
}
$dbState = Invoke-LocalPsql $AdminUser 'postgres' $AdminPassword @"
SELECT CASE WHEN pg_encoding_to_char(encoding)='UTF8' AND pg_get_userbyid(datdba) IN ('$AdminUser','$AppUser')
 THEN 'ready' ELSE 'unsafe' END FROM pg_database WHERE datname='$Database';
"@
if ($dbState -eq 'unsafe') { throw 'Existing database has an unexpected owner or encoding. Choose a dedicated UTF8 database.' }
if (!$dbState) {
    Invoke-LocalPsql $AdminUser 'postgres' $AdminPassword "CREATE DATABASE $Database OWNER $AdminUser ENCODING 'UTF8' TEMPLATE template0;" | Out-Null
}
Invoke-LocalPsql $AdminUser $Database $AdminPassword "GRANT CONNECT ON DATABASE $Database TO $AppUser; ALTER ROLE $AppUser IN DATABASE $Database SET synchronous_commit TO on;" | Out-Null
# Validate the supplied existing password before changing application tables.
Invoke-LocalPsql $AppUser $Database $AppPassword 'SELECT 1;' | Out-Null
Invoke-LocalPsql $AdminUser $Database $AdminPassword (Get-Content $schemaFile -Raw) | Out-Null
$binding = Invoke-LocalPsql $AdminUser $Database $AdminPassword @"
SELECT CASE WHEN EXISTS(SELECT 1 FROM marking.station_settings WHERE id=1 AND (station_id<>'$StationId' OR schema_version<>1))
 THEN 'conflict' ELSE 'ready' END;
"@
if ($binding -ne 'ready') { throw 'StationId conflicts with this database. Existing station binding has been preserved.' }
Invoke-LocalPsql $AdminUser $Database $AdminPassword @"
BEGIN;
INSERT INTO marking.station_settings(id,station_id,schema_version) VALUES(1,'$StationId',1) ON CONFLICT(id) DO NOTHING;
GRANT USAGE ON SCHEMA marking TO $AppUser;
GRANT SELECT,INSERT,UPDATE ON ALL TABLES IN SCHEMA marking TO $AppUser;
GRANT USAGE,SELECT ON SEQUENCE marking.job_sequence TO $AppUser;
REVOKE UPDATE ON marking.print_artifacts FROM $AppUser;
COMMIT;
"@ | Out-Null
$verified = Invoke-LocalPsql $AppUser $Database $AppPassword @"
SELECT CASE WHEN (SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1)='$StationId'
 AND current_setting('fsync')='on' AND current_setting('full_page_writes')='on' AND current_setting('synchronous_commit')='on'
 AND NOT EXISTS(SELECT 1 FROM pg_tables CROSS JOIN (VALUES('SELECT'),('INSERT'),('UPDATE')) p(privilege)
  WHERE schemaname='marking' AND NOT (tablename='print_artifacts' AND p.privilege='UPDATE') AND NOT has_table_privilege(current_user,quote_ident(schemaname)||'.'||quote_ident(tablename),p.privilege))
 AND has_sequence_privilege(current_user,'marking.job_sequence','USAGE')
 AND has_sequence_privilege(current_user,'marking.job_sequence','SELECT') THEN 'ready' ELSE 'failed' END;
SELECT 'Stored jobs: '||count(*) FROM marking.print_jobs;
"@
if (($verified -split '\r?\n')[0] -ne 'ready') { throw 'Application login verification failed.' }
Write-Host "PostgreSQL ready: 127.0.0.1:$Port / $Database / $AppUser / StationId=$StationId"
Write-Host $verified
# Session scope only. Dot-source this script and start the console service from this PowerShell.
$escapedPassword = [Net.NetworkCredential]::new('', $AppPassword).Password.Replace('"','""')
$env:PACKLABELLING_POSTGRES_CONNECTION = "Host=127.0.0.1;Port=$Port;Database=$Database;Username=$AppUser;Password=`"$escapedPassword`";Timeout=3;Command Timeout=5"
$escapedPassword = $null
Write-Host 'PACKLABELLING_POSTGRES_CONNECTION set for this PowerShell session; password was not saved to disk.'
Write-Host "Set StationId=$StationId in the service configuration. Simulation=true still uses in-memory data."
