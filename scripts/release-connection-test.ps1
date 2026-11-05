# Portable DB/PLC connection bench. Called only after Windows and SQL CI jobs pass.
$ErrorActionPreference='Stop'
$repo=$env:GITHUB_REPOSITORY
$source=$env:PACKLABELLING_SOURCE_SHA
if($repo -cne 'paul62/PackLabelling-CSharp' -or !$env:GH_TOKEN -or $source -cnotmatch '^[0-9a-f]{40}$'){throw 'Expected authorized connection-bench Actions context.'}
$actual=& git rev-parse HEAD
if($LASTEXITCODE -ne 0 -or $actual -cne $source){throw 'Checkout does not match the source commit.'}
& git diff --exit-code -- src scripts sql docs plc .github/workflows
if($LASTEXITCODE -ne 0){throw 'Tracked source changed during build.'}
function Assert-CurrentSource {
    $head=& gh api "repos/$repo/git/ref/heads/feature/no-cost-s7" --jq '.object.sha'
    if($LASTEXITCODE -ne 0 -or $head -cne $source){throw 'Source branch changed before publication.'}
}
Assert-CurrentSource
$date=[TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow,'Russian Standard Time')
$tag='s7-test-'+$date.ToString('yyyyMMdd')+'-'+$source.Substring(0,12)
$name='PackLabelling-S7-Test-'+$source.Substring(0,12)+'-Windows-x64.zip'
$package=(Resolve-Path 'artifacts/Windows-x64').Path
$info=Get-Content (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
$config=Get-Content (Join-Path $package 'Service/appsettings.json') -Raw | ConvertFrom-Json
if($info.Commit -cne $source -or !$info.SelfContained -or !$config.Simulation -or $config.ConnectionString -or $config.LocalSqlConnectionString){throw 'Package source/defaults mismatch.'}
if(@($config.Plcs|Where-Object Protocol -CNE 'S7').Count -ne 0 -or @($config.Markers|Where-Object Transport -CNE 'Tcp').Count -ne 0){throw 'No-cost bench must default to S7 and direct TCP printing.'}
$licenses=Get-Content (Join-Path $package 'ThirdPartyLicenses/inventory.json') -Raw|ConvertFrom-Json
if(!$licenses.Accepted -or @($licenses.ReviewRequired).Count -ne 0){throw 'Package license inventory was not accepted.'}
if(Get-ChildItem $package -File -Recurse | Where-Object {$_.FullName -match '[/\\]LocalConfig[/\\]|database-credentials|Setup-x64\.exe$'}){throw 'Private configuration or installer found in the portable package.'}
foreach($required in @('Check-Connections.cmd','Check-Local-Database.cmd','CONNECT-DB-PLC.md','Service/PackLabelling.Service.exe','WinForms/PackLabelling.WinForms.exe','Service/appsettings.ConnectionCheck.Plc.example.json',
    'plc/labeller-s71200-v44/Labeller_S71200_V44.scl','plc/labeller-s71200-v45-v46/Labeller_S71200_V45_V46.scl',
    'plc/labeller-s71200-v45-v46/README.md','plc/labeller-s71200-v45-v46/profiles/fw45.json','plc/labeller-s71200-v45-v46/profiles/fw46.json',
    'Service/appsettings.ConnectionCheck.Udt.example.json','docs/opcua-structured-client.md',
    'START-S7.md','PRINT-TEST.md','Service/appsettings.ConnectionCheck.S7.example.json','plc/labeller-s7/Labeller_S7_V44_V45_V46.scl','plc/labeller-s7/FB_Line_S7.scl','plc/labeller-s7/s7-offsets.tsv','plc/labeller-s7/s7-contract.json')) {
    if(!(Test-Path (Join-Path $package $required))){throw ('Missing connection component: '+$required)}
}
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $name -CompressionLevel Optimal
$archive=(Resolve-Path $name).Path
$hash=$name+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $hash),((Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
$receipt='connection-build.json'
[ordered]@{Commit=$source;Workflow=$env:GITHUB_RUN_ID;SelfContained=$true;Installer=$false;SqlMedia=$false;DefaultSimulation=$true;DefaultPlcProtocol='S7';DefaultPrinterTransport='Tcp';ConnectionModeReadOnly=$true;StandalonePrintTest=$true;LicenseInventory=$true;OpenSourceOnly=$false;FreeClosedSqlSni=$true;PlcFirmwareSources=@('4.4','4.5','4.6');PlcClientModes=@('S7','OpcUa/Scalar','OpcUa/StructuredUdt');TiaCompiled=$false;PhysicalHardwareTested=$false} |
    ConvertTo-Json | Set-Content $receipt -Encoding utf8
$existing=& gh release view $tag --repo $repo --json isDraft,targetCommitish 2>$null
if($LASTEXITCODE -eq 0) {
    $release=$existing | ConvertFrom-Json
    if(!$release.isDraft -or $release.targetCommitish -cne $source){throw 'Refusing to replace a published/different release.'}
} else {
    & gh release create $tag --repo $repo --target $source --draft --prerelease --title ('S7 and standalone print bench '+$date.ToString('dd.MM.yyyy')) --notes-file docs/s7-bench.md
    if($LASTEXITCODE -ne 0){throw 'Draft creation failed.'}
}
& gh release upload $tag $archive $hash $receipt --repo $repo --clobber
if($LASTEXITCODE -ne 0){throw 'Connection ZIP upload failed; draft preserved.'}
$verify=Join-Path (Get-Location) 'verify-connection-release'
& gh release download $tag --repo $repo --dir $verify
if($LASTEXITCODE -ne 0 -or (Get-FileHash (Join-Path $verify $name) -Algorithm SHA256).Hash -cne (Get-FileHash $archive -Algorithm SHA256).Hash){throw 'Downloaded ZIP checksum differs.'}
$unpacked=Join-Path (Get-Location) 'verify-connection-files'
Expand-Archive -LiteralPath (Join-Path $verify $name) -DestinationPath $unpacked
$entries=Get-Content (Join-Path $unpacked 'SHA256SUMS.txt')
foreach($entry in $entries) {
    $parts=$entry -split '  ',2
    if($parts.Count -ne 2 -or $parts[0] -cnotmatch '^[0-9a-f]{64}$' -or $parts[1] -match '(^/|(^|/)\.\.(/|$)|:)' -or
       (Get-FileHash (Join-Path $unpacked $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]){throw 'Invalid ZIP manifest or changed downloaded file.'}
}
if(@(Get-ChildItem $unpacked -File -Recurse).Count -ne $entries.Count+1){throw 'Unlisted package files.'}
Write-Host 'PASS: downloaded connection ZIP and every internal file checksum verified.'
Assert-CurrentSource
& gh release edit $tag --repo $repo --draft=false --prerelease --latest=false
if($LASTEXITCODE -ne 0){throw 'Publication failed; draft preserved.'}
Write-Host "Published https://github.com/$repo/releases/tag/$tag"
