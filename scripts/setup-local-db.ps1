#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PsqlPath = '',
    [ValidateRange(1,65535)][int]$Port = 5432,
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$AdminUser = 'postgres',
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$Database = 'packlabelling',
    [ValidatePattern('(?-i)^[a-z][a-z0-9_]{0,62}$')][string]$AppUser = 'packlabelling',
    [ValidatePattern('(?-i)^[a-z0-9_.-]{1,64}$')][string]$StationId = 'bench-01',
    [string]$SourceConfig = '',
    [string]$DestinationConfig = '',
    [Security.SecureString]$AdminPassword,
    [Security.SecureString]$AppPassword
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run this full setup from Windows PowerShell 5.1 or PowerShell 7 on Windows.' }
$root = Split-Path -Parent $PSScriptRoot
if (!$DestinationConfig) { $DestinationConfig = Join-Path $root 'Service/LocalConfig/appsettings.Local.json' }
if (!$SourceConfig) {
    if (Test-Path -LiteralPath $DestinationConfig) { $SourceConfig = $DestinationConfig }
    else { $SourceConfig = Join-Path $root 'Service/appsettings.json' }
}
if (!(Test-Path -LiteralPath $SourceConfig)) { throw 'Source configuration missing. Extract the full Windows release or pass -SourceConfig.' }
# Parse before database changes. Existing hardware configuration is preserved on repeat.
[void]([IO.File]::ReadAllText((Resolve-Path $SourceConfig).Path) | ConvertFrom-Json)
. (Join-Path $PSScriptRoot 'local-config.ps1')
$parameters = @{PsqlPath=$PsqlPath;Port=$Port;AdminUser=$AdminUser;Database=$Database;AppUser=$AppUser;StationId=$StationId}
if ($AdminPassword) { $parameters.AdminPassword=$AdminPassword }
if ($AppPassword) { $parameters.AppPassword=$AppPassword }
& (Join-Path $PSScriptRoot 'setup-postgresql.ps1') @parameters
Write-PackLabellingLocalConfig -SourceConfig $SourceConfig -DestinationConfig $DestinationConfig -StationId $StationId -ConnectionString $env:PACKLABELLING_POSTGRES_CONNECTION
Write-Host 'Local database, application role, schema, article cache, print archive and sync queue are ready.'
Write-Host 'No application or Windows service was started.'
Write-Host ('Service config: ' + [IO.Path]::GetFullPath($DestinationConfig))
Write-Host 'The configuration retains its Simulation setting. Configure OPC UA, ERP and printers before Simulation=false.'
