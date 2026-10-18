#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SetupPath,[switch]$Offline,[switch]$AllowRestartRequired)
$ErrorActionPreference='Stop'
if($env:OS -ne 'Windows_NT'){throw 'Windows is required.'}
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run as administrator.'}
if(Get-Service 'MSSQL$PACKLABELLING' -ErrorAction SilentlyContinue){throw 'PACKLABELLING instance already exists. Run setup-local-db.ps1.'}
$setup=(Resolve-Path -LiteralPath $SetupPath).Path
if([IO.Path]::GetFileName($setup) -ne 'setup.exe'){throw 'Pass setup.exe from extracted official SQL Server Express media, not the web bootstrapper.'}
$signature=Get-AuthenticodeSignature -LiteralPath $setup
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation'){throw 'Expected a valid Microsoft-signed SQL setup.exe.'}
$account=[Security.Principal.WindowsIdentity]::GetCurrent().Name
# Install initially with Windows authentication: no administrator password is exposed in process arguments.
$argsList=@('/Q','/ACTION=Install','/FEATURES=SQLENGINE','/INSTANCENAME=PACKLABELLING',('/SQLSYSADMINACCOUNTS="'+$account+'"'),'/SQLSVCSTARTUPTYPE=Automatic','/TCPENABLED=0','/NPENABLED=0',('/UpdateEnabled='+(-not $Offline).ToString()),'/IACCEPTSQLSERVERLICENSETERMS')
$process=Start-Process -FilePath $setup -ArgumentList $argsList -PassThru -NoNewWindow -Wait
if($process.ExitCode -eq 3010 -and $AllowRestartRequired){Write-Warning 'SQL Server installation requires a Windows restart.';return 3010}
if($process.ExitCode -eq 3010){throw 'SQL installation succeeded and requires a Windows restart. Restart, then run Setup-Local-Database.cmd.'}
if($process.ExitCode -ne 0){throw ('SQL setup failed, exit code '+$process.ExitCode+'. See Microsoft SQL Server setup logs.')}
Write-Host 'Dedicated Express instance installed. Next: Setup-Local-Database.cmd.'

