#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,15}$')][string]$InstanceName='PACKLABELLING',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,63}$')][string]$Database='PackLabelling',
    [Parameter(Mandatory)][string]$BackupFile
)
$ErrorActionPreference='Stop'
if($env:OS -ne 'Windows_NT'){throw 'Run on Windows as a SQL administrator.'}
$path=[IO.Path]::GetFullPath($BackupFile)
if(Test-Path -LiteralPath $path){throw 'Choose a new backup filename. Existing backups are never overwritten.'}
if(!(Test-Path -LiteralPath (Split-Path -Parent $path))){throw 'Create a protected local backup directory and grant the SQL Server service account write access.'}
Add-Type -AssemblyName System.Data
$c=[Data.SqlClient.SqlConnection]::new(('Server=.\'+$InstanceName+';Database=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'))
try {
    $c.Open();$q=$c.CreateCommand();$q.CommandTimeout=600
    $q.CommandText='BACKUP DATABASE '+('['+$Database+']')+' TO DISK=@path WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;'
    [void]$q.Parameters.AddWithValue('@path',$path);[void]$q.ExecuteNonQuery();$q.Dispose()
    Write-Host ('PASS: database backup and checksum verification: '+$path)
    Write-Host 'Also keep a protected copy of LocalConfig and templates. VERIFYONLY does not replace a trial restore.'
} finally {$c.Dispose()}
