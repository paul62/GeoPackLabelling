# CI only: creates a dedicated database, never uses a production database.
$ErrorActionPreference = 'Stop'
if (!$env:PACKLABELLING_SETUP_TEST_ADMIN_PASSWORD) { throw 'CI PostgreSQL password is required.' }
$admin = ConvertTo-SecureString $env:PACKLABELLING_SETUP_TEST_ADMIN_PASSWORD -AsPlainText -Force
# Test quoting in both SQL and the generated Npgsql connection string.
$appText = 'Bench_2026;O''Brian"X'
$app = ConvertTo-SecureString $appText -AsPlainText -Force
$parameters = @{
    Database='packlabelling_setup_checks'; AppUser='packlabelling_setup_checks'; StationId='setup-check-01'
    AdminPassword=$admin; AppPassword=$app
}
$originalPassword = $env:PGPASSWORD
try {
    & (Join-Path $PSScriptRoot 'setup-postgresql.ps1') @parameters
    if (!$env:PACKLABELLING_POSTGRES_CONNECTION.Contains('Password="Bench_2026;O''Brian""X"')) { throw 'Connection string quoting failed.' }
    $env:PGPASSWORD = $appText
    $psql = (Get-Command psql).Source
    $connection = @('-X','-w','-h','127.0.0.1','-U',$parameters.AppUser,'-d',$parameters.Database,'-v','ON_ERROR_STOP=1','-A','-t')
    $schema = & $psql @connection -c "SELECT (SELECT count(*)=32 FROM information_schema.columns WHERE table_schema='marking' AND table_name='articles') AND to_regclass('marking.print_artifacts') IS NOT NULL AND current_setting('synchronous_commit')='on' AND NOT has_table_privilege(current_user,'marking.print_artifacts','UPDATE') AND NOT (SELECT rolsuper FROM pg_roles WHERE rolname=current_user);"
    if ($LASTEXITCODE -ne 0 -or $schema.Trim() -ne 't') { throw 'Full schema, durability or archive permissions differ.' }
    & $psql @connection -c "INSERT INTO marking.requests VALUES('setup-check',0,clock_timestamp()); INSERT INTO marking.print_jobs(id,station_id,request_key,marker,unit_json,job_sequence,stage,created_utc,updated_utc) VALUES('11111111-1111-1111-1111-111111111111','setup-check-01','setup-check',0,'{}',nextval('marking.job_sequence'),0,clock_timestamp(),clock_timestamp());"
    if ($LASTEXITCODE -ne 0) { throw 'Application write check failed.' }
    & (Join-Path $PSScriptRoot 'setup-postgresql.ps1') @parameters
    $kept = & $psql @connection -c "SELECT (SELECT count(*) FROM marking.print_jobs)=1 AND (SELECT count(*) FROM marking.requests)=1 AND (SELECT last_value=1 AND is_called FROM marking.job_sequence);"
    if ($LASTEXITCODE -ne 0 -or $kept.Trim() -ne 't') { throw 'Setup repeat changed jobs or the sequence.' }
    $parameters.StationId = 'wrong-station'
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'setup-postgresql.ps1') @parameters } catch {
        if ($_.Exception.Message -notlike '*StationId conflicts*') { throw }; $rejected = $true
    }
    if (!$rejected) { throw 'Different station was accepted.' }
    $parameters.StationId = 'setup-check-01'
    $parameters.AppPassword = ConvertTo-SecureString 'Wrong_password_2026' -AsPlainText -Force
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'setup-postgresql.ps1') @parameters } catch {
        if ($_.Exception.Message -notlike '*PostgreSQL operation failed*') { throw }; $rejected = $true
    }
    if (!$rejected) { throw 'Wrong application password was accepted.' }
    Write-Host 'PASS: PostgreSQL setup, application writes, repeat without data/sequence loss, station mismatch rejection, password verification and special-character quoting.'
} finally { $env:PGPASSWORD = $originalPassword }
