#requires -Version 5.1
[CmdletBinding()]
param([string]$InstallerDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$InstallerDirectory){$InstallerDirectory=Join-Path $root 'artifacts/Installer-AppOnly'}
$folder=(Resolve-Path -LiteralPath $InstallerDirectory).Path
$exe=@(Get-ChildItem -LiteralPath $folder -Filter '*-AppOnly-Setup-x64.exe' -File)
if($exe.Count -ne 1){throw 'Exactly one AppOnly installer EXE is required.'}
$metadata=Get-Content -LiteralPath ($exe[0].FullName+'.build.json') -Raw|ConvertFrom-Json
if($metadata.IncludesSqlServer -ne $false -or $metadata.Type -ne 'PackLabelling-AppOnly' -or
   $metadata.RequiresExistingSqlService -ne 'MSSQL$PACKLABELLING'){throw 'The installer unexpectedly contains SQL Server media.'}
$sha=(Get-FileHash -LiteralPath $exe[0].FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if($sha -cne $metadata.SetupSha256){throw 'AppOnly installer SHA-256 differs from build receipt.'}
if(!(Test-Path -LiteralPath ($exe[0].FullName+'.sha256'))){throw 'Missing AppOnly installer SHA-256 file.'}
$service=Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue
if(!$service) {
    $target=Join-Path $env:TEMP ('PackLabelling-AppOnly-Check-'+[guid]::NewGuid().ToString('N'))
    # NSIS /D= must be last; no license acknowledgement required for AppOnly.
    $p=Start-Process -FilePath $exe[0].FullName -ArgumentList @('/S','/STATIONID=app-check-01',('/D='+$target)) -Wait -PassThru
    if($p.ExitCode -eq 0){throw 'AppOnly installer accepted a missing SQL Server Express instance.'}
    if(Test-Path -LiteralPath $target){throw 'AppOnly installer modified the installation directory without SQL Server Express.'}
    if(Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue){throw 'AppOnly installer registered an equipment service without SQL Server Express.'}
    Write-Host 'PASS: missing SQL Express is rejected before application files or service registration.'
} else {
    Write-Host 'Existing SQL Server Express found; no automated installation into an existing host was attempted.'
}
Write-Host ('PASS: AppOnly EXE integrity: '+$sha)
