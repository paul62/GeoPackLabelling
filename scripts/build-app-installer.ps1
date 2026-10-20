#requires -Version 5.1
[CmdletBinding()]
param([string]$PackageDirectory='',[string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$PackageDirectory){$PackageDirectory=Join-Path $root 'artifacts/Windows-x64'}
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'artifacts/Installer-AppOnly'}
$package=(Resolve-Path -LiteralPath $PackageDirectory).Path
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $output){throw 'Select a new, empty installer output directory.'}
New-Item -ItemType Directory -Path $output|Out-Null
$compiler=Get-Command makensis.exe -ErrorAction SilentlyContinue|Select-Object -First 1
if(!$compiler){
    foreach($candidate in @("${env:ProgramFiles(x86)}\NSIS\makensis.exe","$env:ProgramFiles\NSIS\makensis.exe")){
        if(Test-Path -LiteralPath $candidate){$compiler=Get-Item -LiteralPath $candidate;break}
    }
}
if(!$compiler){throw 'NSIS is missing. Install NSIS on the build machine (for example with choco install nsis).'}
$makensis=if($compiler -is [Management.Automation.CommandInfo]){$compiler.Source}else{$compiler.FullName}
$work=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-AppOnly-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work|Out-Null
try {
    $payload=Join-Path $work 'payload'
    Copy-Item -LiteralPath $package -Destination $payload -Recurse
    foreach($relative in @('Service/PackLabelling.Service.exe','WinForms/PackLabelling.WinForms.exe',
        'scripts/complete-install.ps1','scripts/setup-local-db.ps1','scripts/setup-sql-express.ps1',
        'sql/009-mssql-local.sql','docs/app-installer.md','build-info.json')){
        if(!(Test-Path -LiteralPath (Join-Path $payload $relative))){throw ('Missing application installer payload file: '+$relative)}
    }
    $release=Get-Content -LiteralPath (Join-Path $root 'release.json') -Raw|ConvertFrom-Json
    $buildInfo=Get-Content -LiteralPath (Join-Path $payload 'build-info.json') -Raw|ConvertFrom-Json
    $meta=[ordered]@{
        Type='PackLabelling-AppOnly';Tag=$release.tag;Commit=$buildInfo.Commit
        IncludesSqlServer=$false;RequiresExistingSqlService='MSSQL$PACKLABELLING'
        Compiler=(Get-Item -LiteralPath $makensis).VersionInfo.ProductVersion
        CreatedUtc=[DateTime]::UtcNow.ToString('o')
    }
    [IO.File]::WriteAllText((Join-Path $payload 'app-installer.json'),($meta|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    $checksum=Join-Path $payload 'SHA256SUMS.txt'
    if(Test-Path -LiteralPath $checksum){Remove-Item -LiteralPath $checksum -Force}
    $lines=Get-ChildItem -LiteralPath $payload -File -Recurse|Sort-Object FullName|ForEach-Object {
        $relative=$_.FullName.Substring($payload.Length+1).Replace('\','/')
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$relative
    }
    [IO.File]::WriteAllLines($checksum,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    $name='PackLabelling-'+$release.tag+'-AppOnly-Setup-x64.exe'
    $exe=Join-Path $output $name
    $version=$release.tag.TrimStart('v')
    $args=@('/V3','/DEXTERNAL_SQL',('/DAPP_VERSION='+$version),('/DOUTPUT_FILE='+$exe),
        ('/DPAYLOAD_DIR='+$payload),('/DDRIVER_FILE='+(Join-Path $PSScriptRoot 'complete-install.ps1')),
        (Join-Path $root 'installer/PackLabelling.nsi'))
    & $makensis @args
    if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $exe)){throw 'NSIS AppOnly compiler failed.'}
    $meta['SetupSha256']=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText(($exe+'.sha256'),($meta['SetupSha256']+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText(($exe+'.build.json'),($meta|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    Write-Host ('PASS: built PackLabelling EXE without SQL Server payload: '+$exe)
} finally {
    if(Test-Path -LiteralPath $work){Remove-Item -LiteralPath $work -Recurse -Force}
}
