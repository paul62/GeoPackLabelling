# CI-only end-to-end test of the exact Windows scripts shipped in the release.
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:OS -ne 'Windows_NT'){throw 'This installer check is limited to disposable Windows GitHub Actions runners.'}
$directory=Join-Path $env:RUNNER_TEMP 'PackLabelling-SqlExpress'
New-Item -ItemType Directory -Force $directory|Out-Null
$bootstrap=Join-Path $directory 'SQL2025-SSEI-Expr.exe'
Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/?linkid=2216019&clcid=0x409' -OutFile $bootstrap -UseBasicParsing
function Assert-MicrosoftSignature([string]$File){
    $signature=Get-AuthenticodeSignature -LiteralPath $File
    if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation'){throw 'SQL installer must have a valid Microsoft signature.'}
}
function Invoke-CheckedProcess([string]$File,[string[]]$Arguments){
    $process=Start-Process -FilePath $File -ArgumentList $Arguments -PassThru -NoNewWindow
    while(!$process.WaitForExit(1000)){}
    if($process.ExitCode -ne 0){throw ('Installer phase failed, exit code '+$process.ExitCode)}
}
Assert-MicrosoftSignature $bootstrap
Invoke-CheckedProcess $bootstrap @('/Action=Download','/MediaType=Expr',('/MediaPath="'+$directory+'"'),'/Quiet','/Language=en-US')
$media=Get-ChildItem -LiteralPath $directory -Filter 'SQLEXPR*_x64_*.exe'|Select-Object -First 1
if(!$media){$media=Get-ChildItem -LiteralPath $directory -Filter 'SQLEXPR*.exe'|Select-Object -First 1}
if(!$media){throw 'Downloaded Express media is missing.'}
Assert-MicrosoftSignature $media.FullName
$extracted=Join-Path $directory 'media'
Invoke-CheckedProcess $media.FullName @('/q',('/x:"'+$extracted+'"'))
& (Join-Path $PSScriptRoot 'install-sql-express.ps1') -SetupPath (Join-Path $extracted 'setup.exe')
& (Join-Path $PSScriptRoot 'check-sql-express-setup.ps1')
