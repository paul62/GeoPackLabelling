#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$InstanceName='PACKLABELLING',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,63}$')][string]$Database='PackLabelling',
    [string]$BackupFile=''
)
$ErrorActionPreference='Stop'
if($env:OS -ne 'Windows_NT'){throw 'Run on Windows as a local SQL administrator.'}
$service=Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue
if($service -and $service.Status -ne 'Stopped'){throw 'Stop PackLabelling.Equipment before updating the database.'}
$root=Split-Path -Parent $PSScriptRoot
$path=Join-Path $root 'sql/009-mssql-local.sql'
$schema=[IO.File]::ReadAllText($path)
Add-Type -AssemblyName System.Data
$connection=[Data.SqlClient.SqlConnection]::new(('Server=.\'+$InstanceName+';Database='+$Database+';Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'))
try {
    $connection.Open()
    $command=$connection.CreateCommand()
    try {
        $command.CommandTimeout=30
        $command.CommandText="IF OBJECT_ID(N'marking.station_settings',N'U') IS NULL THROW 51000,'Not an existing PackLabelling database.',1;"
        [void]$command.ExecuteNonQuery()
        $command.CommandText='SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1'
        $stationId=$command.ExecuteScalar()
        if($stationId -isnot [string] -or !$stationId){throw 'The existing station identity could not be verified.'}
        if(!$BackupFile){
            $command.CommandText="SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))"
            $backupDir=$command.ExecuteScalar()
            if($backupDir -isnot [string] -or !$backupDir){throw 'SQL Server did not return a backup directory. Specify -BackupFile.'}
            $backupName=$Database+'-before-update-'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N')+'.bak'
            $BackupFile=Join-Path $backupDir $backupName
        }
        & (Join-Path $PSScriptRoot 'backup-local-db.ps1') -InstanceName $InstanceName -Database $Database -BackupFile $BackupFile
        $command.CommandTimeout=600
        $command.CommandText="SET QUOTED_IDENTIFIER ON;`n"+$schema
        [void]$command.ExecuteNonQuery()
        $command.CommandText=@'
SELECT CASE WHEN OBJECT_ID(N'marking.batches',N'U') IS NOT NULL
 AND OBJECT_ID(N'marking.print_qr_reservations',N'U') IS NOT NULL
 AND OBJECT_ID(N'marking.reserve_print_qr',N'P') IS NOT NULL
 AND OBJECT_ID(N'marking.delete_empty_batch',N'P') IS NOT NULL
 AND COL_LENGTH(N'dbo.LabelData',N'BatchNumber') IS NULL AND COL_LENGTH(N'dbo.LabelData',N'BatchDate') IS NULL
 THEN (SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1) ELSE NULL END
'@
        if($command.ExecuteScalar() -cne $stationId){throw 'The schema could not be verified. Review the SQL output before starting the service.'}
        Write-Host ('PASS: schema updated in .\'+$InstanceName+'/'+$Database)
    } finally {$command.Dispose()}
} finally {$connection.Dispose()}
