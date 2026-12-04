#requires -Version 5.1
[CmdletBinding()]
param([string]$PackageDirectory='',[string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$PackageDirectory){$PackageDirectory=Join-Path $root 'artifacts/Windows-x64'}
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'artifacts/Installer'}
$package=(Resolve-Path -LiteralPath $PackageDirectory).Path
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path $output){throw 'Choose an empty installer output directory.'}
New-Item -ItemType Directory -Path $output|Out-Null
$work=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-Installer-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work|Out-Null
function Assert-Microsoft([string]$Path){
    $s=Get-AuthenticodeSignature -LiteralPath $Path
    if($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation'){throw ('Invalid Microsoft signature: '+[IO.Path]::GetFileName($Path))}
}
function Run-Checked([string]$Path,[string[]]$Arguments){$p=Start-Process -FilePath $Path -ArgumentList $Arguments -Wait -PassThru -NoNewWindow;if($p.ExitCode -ne 0){throw ('Build tool failed: '+[IO.Path]::GetFileName($Path)+' / '+$p.ExitCode)}}
$nsisZip=Join-Path $work 'nsis-3.13.zip'
$nsisUrl='https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip'
$nsisExpected='ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8'
# Pinned to the NSIS project's canonical release-data SHA-256 for 3.13.
# A mirror returning an HTML download page is rejected before extraction/execution.
$nsisUrls=@($nsisUrl,
 'https://netix.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip',
 'https://phoenixnap.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip',
 'https://master.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip?viasf=1')
$compilerDownloaded=$false
foreach($candidate in $nsisUrls){
    try {
        & curl.exe --fail --location --silent --show-error --connect-timeout 20 --max-time 120 --output $nsisZip $candidate
        if($LASTEXITCODE -eq 0 -and (Get-FileHash $nsisZip -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $nsisExpected){$compilerDownloaded=$true;break}
        Write-Warning 'NSIS mirror did not provide the expected release archive; trying another mirror.'
    } catch {Write-Warning 'NSIS mirror download failed; trying another mirror.'}
}
if(!$compilerDownloaded){throw 'Could not obtain the NSIS 3.13 archive matching the official SHA-256.'}
Expand-Archive -LiteralPath $nsisZip -DestinationPath (Join-Path $work 'nsis')
$compiler=Get-ChildItem -LiteralPath (Join-Path $work 'nsis') -Filter makensis.exe -Recurse|Select-Object -First 1
if(!$compiler){throw 'NSIS 3.13 compiler is missing.'}

$bootstrap=Join-Path $work 'SQL-SSEI-Expr.exe'
$sqlUrl='https://go.microsoft.com/fwlink/?linkid=2216019&clcid=0x409'
Invoke-WebRequest -UseBasicParsing -Uri $sqlUrl -OutFile $bootstrap
Assert-Microsoft $bootstrap
Run-Checked $bootstrap @('/Action=Download','/MediaType=Core',('/MediaPath="'+$work+'"'),'/Quiet','/Language=en-US')
$media=Get-ChildItem -LiteralPath $work -Filter 'SQLEXPR*.exe'|Where-Object {$_.Name -notlike '*ADV*'}|Select-Object -First 1
if(!$media){throw 'Full Express x64 media was not downloaded.'}
Assert-Microsoft $media.FullName
$extracted=Join-Path $work 'sql-extracted'
Run-Checked $media.FullName @('/q',('/x:"'+$extracted+'"'))
Assert-Microsoft (Join-Path $extracted 'setup.exe')
$sqlVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $extracted 'setup.exe')).ProductVersion
if($sqlVersion -notmatch '^(16|17)\.'){throw ('Unsupported SQL Server media version: '+$sqlVersion)}
$license=Get-ChildItem -LiteralPath $extracted -Recurse -File|Where-Object {$_.Name -match '(?i)license.*expr.*\.(rtf|txt)$' -and $_.FullName -match '[\\/]1033[\\/]'}|Select-Object -First 1
if(!$license){$license=Get-ChildItem -LiteralPath $extracted -Recurse -File|Where-Object {$_.Name -ieq 'LICENSE.RTF' -and $_.FullName -match '[\\/]1033[\\/]'}|Select-Object -First 1}
if(!$license){$found=(Get-ChildItem -LiteralPath $extracted -Recurse -File|Where-Object {$_.Name -match '(?i)license'}|Select-Object -First 25 -ExpandProperty FullName)-join '; ';throw ('English SQL Express license terms were not found. Candidates: '+$found)}
Write-Host ('Verified Microsoft SQL Server media '+$sqlVersion+'; license: '+$license.Name)
$payload=Join-Path $work 'payload';Copy-Item -LiteralPath $package -Destination $payload -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'complete-install.ps1') -Destination (Join-Path $payload 'scripts/complete-install.ps1') -Force
Copy-Item -LiteralPath (Join-Path $root 'docs/offline-installer.md') -Destination (Join-Path $payload 'docs/offline-installer.md') -Force
$licenseDir=Join-Path $payload 'licenses';New-Item -ItemType Directory $licenseDir|Out-Null
Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $licenseDir 'SQL-Server-Express-license.rtf')
$notice=@'
This installer is built using NSIS 3.13 by the NSIS contributors.
NSIS source, license and LZMA linking exception: https://nsis.sourceforge.io/License
NSIS 3.13 source: https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/
Microsoft SQL Server Express is redistributed unmodified from Microsoft-signed media.
SQL Server is subject to the Microsoft license terms included in this folder and displayed by setup.
PackLabelling, NSIS and SQL Server are separate products. NSIS contributors and Microsoft do not provide warranties for PackLabelling.
'@
[IO.File]::WriteAllText((Join-Path $licenseDir 'THIRD-PARTY.txt'),$notice,[Text.UTF8Encoding]::new($false))
$spec=Get-Content (Join-Path $root 'release.json') -Raw|ConvertFrom-Json
$info=Get-Content (Join-Path $payload 'build-info.json') -Raw|ConvertFrom-Json
$sqlHash=(Get-FileHash -LiteralPath $media.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$metadata=[ordered]@{Tag=$spec.tag;Commit=$info.Commit;InstallerCommit=$env:GITHUB_SHA;SqlVersion=$sqlVersion;SqlSha256=$sqlHash;SqlDownloadSource=$sqlUrl;Compiler='NSIS 3.13';CompilerArchiveSha256=(Get-FileHash $nsisZip -Algorithm SHA256).Hash.ToLowerInvariant();Offline=$true}
[IO.File]::WriteAllText((Join-Path $payload 'installer-media.json'),($metadata|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
Remove-Item -LiteralPath (Join-Path $payload 'SHA256SUMS.txt')
$manifest=Get-ChildItem -LiteralPath $payload -File -Recurse|Sort-Object FullName|ForEach-Object {
    $relative=$_.FullName.Substring($payload.Length+1).Replace('\','/')
    '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$relative
}
[IO.File]::WriteAllLines((Join-Path $payload 'SHA256SUMS.txt'),[string[]]$manifest,[Text.UTF8Encoding]::new($false))
$exe=Join-Path $output ('PackLabelling-'+$spec.tag+'-Setup-x64.exe')
$version=$spec.tag.Substring(1)
$arguments=@('/V3',('/DAPP_VERSION='+$version),('/DOUTPUT_FILE='+$exe),('/DPAYLOAD_DIR='+$payload),('/DSQL_MEDIA='+$media.FullName),('/DLICENSE_FILE='+$license.FullName),('/DDRIVER_FILE='+(Join-Path $PSScriptRoot 'complete-install.ps1')),(Join-Path $root 'installer/PackLabelling.nsi'))
& $compiler.FullName @arguments
if($LASTEXITCODE -ne 0 -or !(Test-Path $exe)){throw 'NSIS compilation failed.'}
$digest=(Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText(($exe+'.sha256'),($digest+'  '+[IO.Path]::GetFileName($exe)+"`n"),[Text.UTF8Encoding]::new($false))
$metadata['SetupSha256']=$digest
[IO.File]::WriteAllText(($exe+'.build.json'),($metadata|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
Write-Host ('Built single-file offline installer: '+$exe)
Write-Host ('Embedded SQL Server version: '+$sqlVersion)
