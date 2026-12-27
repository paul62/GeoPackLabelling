# Portable DB/PLC connection bench. Called only after Windows and SQL CI jobs pass.
param([switch]$MsiOnly,[switch]$MsiAndPlc)
$ErrorActionPreference='Stop'
$repo=$env:GITHUB_REPOSITORY
$source=$env:PACKLABELLING_SOURCE_SHA
$sourceBranch=$env:PACKLABELLING_SOURCE_BRANCH
if(!$sourceBranch){$sourceBranch='feature/no-cost-s7'}
if($sourceBranch -cnotin @('feature/no-cost-s7','feature/pc-watchdog-operator-tools','feature/admin-settings-registry','release/v0.3.21','release/v0.3.22','release/v0.3.23','release/v0.3.24','release/v0.3.25','release/v0.3.26','release/v0.3.27','release/v0.3.28','release/v0.3.29','release/v0.3.30','release/v0.3.31','release/v0.3.32','release/v0.3.33','release/v0.3.34','release/v0.3.35','release/v0.3.36','release/v0.3.37','release/v0.3.38','release/v0.3.39','release/v0.3.40','release/v0.3.41','release/v0.3.42','release/v0.3.43','release/v0.3.44','release/v0.3.45','release/v0.3.46','release/v0.3.47','release/v0.3.48','release/v0.3.49','release/v0.3.50','release/v0.3.51','release/v0.3.52','release/v0.3.53')){throw 'Unexpected release source branch.'}
if($repo -cnotin @('paul62/PackLabelling-CSharp','paul62/GeoPackLabelling') -or !$env:GH_TOKEN -or $source -cnotmatch '^[0-9a-f]{40}$'){throw 'Expected authorized connection-bench Actions context.'}
$actual=& git rev-parse HEAD
if($LASTEXITCODE -ne 0 -or $actual -cne $source){throw 'Checkout does not match the source commit.'}
& git diff --exit-code -- src scripts sql docs plc .github/workflows
if($LASTEXITCODE -ne 0){throw 'Tracked source changed during build.'}
function Assert-CurrentSource {
    $head=& gh api "repos/$repo/git/ref/heads/$sourceBranch" --jq '.object.sha'
    if($LASTEXITCODE -ne 0 -or $head -cne $source){throw 'Source branch changed before publication.'}
}
Assert-CurrentSource
$date=[TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow,'Russian Standard Time')
$spec=Get-Content release.json -Raw|ConvertFrom-Json
$tag=$spec.tag
if($tag -cnotmatch '^v[0-9]+[.][0-9]+[.][0-9]+$'){throw 'Invalid release version.'}
$name='PackLabelling-'+$tag+'-Windows-x64.zip'
$package=(Resolve-Path 'artifacts/Windows-x64').Path
$info=Get-Content (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
$config=Get-Content (Join-Path $package 'Service/appsettings.json') -Raw | ConvertFrom-Json
$contract=Get-Content (Join-Path $package 'plc/labeller-s7/s7-contract.json') -Raw | ConvertFrom-Json
if($contract.Version -ne 2 -or $contract.TotalBytes -ne 352 -or $info.PlcNativeLayout -ne 2 -or !$info.PcWatchdog -or !$info.CheckboxOnlyControl -or !$info.AdministratorSettings -or !$info.RegistryConfiguration){throw 'PC watchdog release requires native S7 layout 2 and its migration instructions.'}
if($info.Version -cne $tag.Substring(1) -or !$info.VisualMxlBindings -or !$info.VisualBindingEditorV2 -or !$info.ConfigurableQrMargin){throw 'Release version or visual MXL editor metadata mismatch.'}
if($info.Commit -cne $source -or !$info.SelfContained -or $config.Simulation -or $config.ConnectionString -or $config.LocalSqlConnectionString){throw 'Package source/defaults mismatch.'}
if(@($config.Plcs|Where-Object Protocol -CNE 'S7').Count -ne 0 -or @($config.Markers|Where-Object Transport -CNE 'WindowsDriver').Count -ne 0){throw 'No-cost bench must default to S7 and Windows driver printing.'}
$licenses=Get-Content (Join-Path $package 'ThirdPartyLicenses/inventory.json') -Raw|ConvertFrom-Json
if(!$licenses.Accepted -or @($licenses.ReviewRequired).Count -ne 0){throw 'Package license inventory was not accepted.'}
if(Test-Path (Join-Path $package 'Start-Demo.cmd')){throw 'Test launcher found in the production package.'}
if(Get-ChildItem $package -File -Recurse | Where-Object {$_.FullName -match '[/\\]LocalConfig[/\\]|database-credentials|Setup-x64\.exe$'}){throw 'Private configuration or installer found in the portable package.'}
foreach($required in @('Start-PackLabelling.cmd','WINDOWS-STARTUP.md','START-S7.md','PRINT-TEST.md','WINDOWS-PRINTER-SETUP.md','PC-WATCHDOG-AND-TOOLS.md','MARKING-CONTROLS.md','ADMINISTRATOR-SETTINGS.md',
    'Service/PackLabelling.Service.exe','WinForms/PackLabelling.WinForms.exe','Update-Local-Database.cmd','Install-Service.cmd','Transfer-Print-Queues.cmd','sql/009-mssql-local.sql','Service/appsettings.ConnectionCheck.S7.example.json',
    'plc/labeller-s7/01_Types.scl','plc/labeller-s7/DB_Interface.scl','plc/labeller-s7/02_FB_LABELLER.scl','plc/labeller-s7/ApplicatorExample.scl',
    'plc/labeller-s7/winder/FB_WinderExchange.scl','plc/labeller-s7/palletizer/FB_PalletizerExchange.scl','plc/labeller-s7/s7-contract.json')) {
    if(!(Test-Path (Join-Path $package $required))){throw ('Missing release component: '+$required)}
}
$installerAssets=@()
if($env:PACKLABELLING_MSI_PATH) {
    $msi=(Resolve-Path -LiteralPath $env:PACKLABELLING_MSI_PATH).Path
    $msiHash=(Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant()
    $msiTest=Get-Content -LiteralPath ($msi+'.test.json') -Raw|ConvertFrom-Json
    if(!$msiTest.Passed -or $msiTest.Hash -cne $msiHash -or $msiTest.AppCommit -cne $source -or $msiTest.InstallerCommit -cne $source) {
        throw 'Installer is missing its successful Windows validation or does not match the application.'
    }
    $msiChecksum=$msi+'.sha256'
    Set-Content -LiteralPath $msiChecksum -Encoding ascii -Value ($msiHash+'  '+(Split-Path -Leaf $msi))
    $installerAssets=@($msi,$msiChecksum,($msi+'.test.json'))
}
if($tag -in @('v0.3.40','v0.3.41','v0.3.42','v0.3.43','v0.3.44','v0.3.45','v0.3.46','v0.3.47','v0.3.48','v0.3.49','v0.3.50') -and !$installerAssets.Count){throw 'This release requires the tested MSI.'}
function Ensure-ReleaseDraft {
    $existing=& gh release view $tag --repo $repo --json isDraft,targetCommitish 2>$null
    if($LASTEXITCODE -eq 0) {
        $release=$existing | ConvertFrom-Json
        if(!$release.isDraft -or $release.targetCommitish -cne $source){throw 'Refusing to replace a published/different release.'}
    } else {
        & gh release create $tag --repo $repo --target $source --draft --title $spec.title --notes-file ('docs/release-'+$tag+'.md')
        if($LASTEXITCODE -ne 0){throw 'Draft creation failed.'}
    }
}
function New-SclArchive {
    & python -B plc/labeller-s7/build_package.py --archive artifacts/PLC | Out-Host
    if($LASTEXITCODE -ne 0){throw 'SCL archive creation failed.'}
    $sclArchives=@(Get-ChildItem artifacts/PLC -File -Filter 'PackLabelling-PLC-S7-v*-SCL.zip')
    if($sclArchives.Count -ne 1){throw 'Expected one versioned SCL archive.'}
    return $sclArchives[0]
}
function New-MsiAndPlcArchive($sclArchive) {
    $sclVersion=[regex]::Match($sclArchive.Name,'v[0-9]+[.][0-9]+').Value
    if(!$sclVersion){throw 'Missing PLC archive version.'}
    $name='PackLabelling-'+$tag+'-MSI-and-PLC-S7-'+$sclVersion+'.zip'
    Compress-Archive -LiteralPath @($msi,$sclArchive.FullName) -DestinationPath $name -CompressionLevel NoCompression
    return (Resolve-Path -LiteralPath $name).Path
}
if($MsiOnly -or $MsiAndPlc) {
    if(!$installerAssets.Count){throw 'The release requires the tested MSI.'}
    $assets=@($msi,$msiChecksum)
    $expectedHashes=@{(Split-Path -Leaf $msi)=$msiHash}
    if($MsiAndPlc) {
        $sclArchive=New-SclArchive
        $bundle=New-MsiAndPlcArchive $sclArchive
        $bundleName=Split-Path -Leaf $bundle
        $bundleHash=(Get-FileHash -LiteralPath $bundle -Algorithm SHA256).Hash.ToLowerInvariant()
        $bundleChecksum=$bundle+'.sha256'
        Set-Content -LiteralPath $bundleChecksum -Encoding ascii -Value ($bundleHash+'  '+$bundleName)
        $assets+=@($bundle,$bundleChecksum)
        $expectedHashes[$bundleName]=$bundleHash
    }
    Ensure-ReleaseDraft
    & gh release upload $tag @assets --repo $repo --clobber
    if($LASTEXITCODE -ne 0){throw 'Asset upload failed; draft preserved.'}
    $verify=Join-Path (Get-Location) 'verify-msi-release'
    foreach($asset in $expectedHashes.Keys) {
        & gh release download $tag --repo $repo --pattern $asset --dir $verify
        if($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath (Join-Path $verify $asset)).Hash.ToLowerInvariant() -cne $expectedHashes[$asset]) {
            throw "Downloaded checksum differs: $asset."
        }
    }
    Assert-CurrentSource
    & gh release edit $tag --repo $repo --draft=false --prerelease=false --latest=true
    if($LASTEXITCODE -ne 0){throw 'Publication failed; draft preserved.'}
    return
}
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $name -CompressionLevel Optimal
$archive=(Resolve-Path $name).Path
$hash=$name+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $hash),((Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
$receipt='release-build.json'
& python -B scripts/package-visual-studio-source.py --commit $source --output artifacts/Source --build
if($LASTEXITCODE -ne 0){throw 'Visual Studio source archive verification failed.'}
$sourceShort=$source.Substring(0,12)
$sourceOriginal=Join-Path (Get-Location) ('artifacts/Source/PackLabelling-VisualStudio-'+$sourceShort+'.zip')
$sourceName='PackLabelling-'+$tag+'-VisualStudio.zip'
$sourceArchive=Join-Path (Get-Location) $sourceName
Copy-Item -LiteralPath $sourceOriginal -Destination $sourceArchive
$sourceHash=$sourceName+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $sourceHash),((Get-FileHash $sourceArchive -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$sourceName+"`n"),[Text.UTF8Encoding]::new($false))
$sclArchive=New-SclArchive
if($installerAssets.Count -gt 0) {
    $bundle=New-MsiAndPlcArchive $sclArchive
    $bundleHash=(Get-FileHash -LiteralPath $bundle -Algorithm SHA256).Hash
    $installerAssets+=@($bundle)
}
[ordered]@{Commit=$source;Workflow=$env:GITHUB_RUN_ID;SelfContained=$true;Installer=($installerAssets.Count -gt 0);SqlMedia=$false;DefaultSimulation=$false;RealSqlOnly=$true;TestLauncher=$false;DefaultPlcProtocol='S7';DefaultPrinterTransport='WindowsDriver';ConnectionModeReadOnly=$true;StandalonePrintTest=$true;LicenseInventory=$true;OpenSourceOnly=$false;FreeClosedSqlSni=$true;PlcFirmwareSources=@('4.4','4.5','4.6');PlcClientModes=@('S7');TiaCompiled=$false;PhysicalHardwareTested=$false} |
    ConvertTo-Json | Set-Content $receipt -Encoding utf8
Ensure-ReleaseDraft
$editorShot=Join-Path (Get-Location) 'artifacts/Labels/mxl-bindings-form.png'
$fieldsShot=Join-Path (Get-Location) 'artifacts/Labels/mxl-custom-fields.png'
if(!(Test-Path $editorShot) -or !(Test-Path $fieldsShot)){throw 'Actual Windows editor screenshots are missing.'}
$reviewShots=@()
if($spec.visualReview) {
    $reviewNames=@('form-demo-printer-dropdown.png.1600x900.png',
        'form-demo-printer-dropdown.png.tab-5.png')
    if($tag -ne 'v0.3.33'){$reviewNames+=@('form-demo-printer-dropdown.png.batch-online.png','form-demo-printer-dropdown.png.batch-offline.png')}
    if($tag -eq 'v0.3.33'){$reviewNames+=@('form-demo-printer-dropdown.png.tab-1.png','form-demo-printer-dropdown.png.batches.png')}
    if($tag -eq 'v0.3.31'){$reviewNames+='form-demo-printer-dropdown.png.batches.png'}
    if($tag -eq 'v0.3.32'){$reviewNames+=@('form-demo-printer-dropdown.png.tab-4.png','form-demo-printer-dropdown.png.batches.png')}
    $reviewShots=$reviewNames | ForEach-Object {
        $path=Join-Path 'artifacts/Labels' $_
        if(!(Test-Path $path)){throw ('Windows review screenshot missing: '+$path)}
        (Resolve-Path $path).Path
    }
}
& gh release upload $tag $archive $hash $receipt $sourceArchive $sourceHash $sclArchive.FullName $editorShot $fieldsShot @reviewShots @installerAssets --repo $repo --clobber
if($LASTEXITCODE -ne 0){throw 'Connection ZIP upload failed; draft preserved.'}
$verify=Join-Path (Get-Location) 'verify-connection-release'
& gh release download $tag --repo $repo --dir $verify
if($LASTEXITCODE -ne 0 -or (Get-FileHash (Join-Path $verify $name) -Algorithm SHA256).Hash -cne (Get-FileHash $archive -Algorithm SHA256).Hash){throw 'Downloaded ZIP checksum differs.'}
if((Get-FileHash (Join-Path $verify $sourceName) -Algorithm SHA256).Hash -cne (Get-FileHash $sourceArchive -Algorithm SHA256).Hash){throw 'Downloaded Visual Studio archive checksum differs.'}
if($installerAssets.Count -gt 0 -and
   (Get-FileHash -LiteralPath (Join-Path $verify (Split-Path -Leaf $msi)) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $msiHash) {
    throw 'Downloaded MSI checksum differs.'
}
if($installerAssets.Count -gt 0 -and (Get-FileHash -LiteralPath (Join-Path $verify $bundle) -Algorithm SHA256).Hash -cne $bundleHash) {
    throw 'Downloaded MSI and PLC bundle checksum differs.'
}
if((Get-FileHash (Join-Path $verify $sclArchive.Name) -Algorithm SHA256).Hash -cne (Get-FileHash $sclArchive.FullName -Algorithm SHA256).Hash){throw 'Downloaded SCL archive checksum differs.'}
$unpacked=Join-Path (Get-Location) 'verify-connection-files'
Expand-Archive -LiteralPath (Join-Path $verify $name) -DestinationPath $unpacked
$entries=Get-Content (Join-Path $unpacked 'SHA256SUMS.txt')
foreach($entry in $entries) {
    $parts=$entry -split '  ',2
    if($parts.Count -ne 2 -or $parts[0] -cnotmatch '^[0-9a-f]{64}$' -or $parts[1] -match '(^/|(^|/)\.\.(/|$)|:)' -or
       (Get-FileHash -LiteralPath (Join-Path $unpacked $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]){throw 'Invalid ZIP manifest or changed downloaded file.'}
}
if(@(Get-ChildItem $unpacked -File -Recurse).Count -ne $entries.Count+1){throw 'Unlisted package files.'}
Write-Host 'PASS: downloaded connection ZIP and every internal file checksum verified.'
Assert-CurrentSource
if($spec.visualReview) {
    Write-Host "Checked release draft ready for visual review: https://github.com/$repo/releases"
    exit 0
}
& gh release edit $tag --repo $repo --draft=false --prerelease=false --latest=true
if($LASTEXITCODE -ne 0){throw 'Publication failed; draft preserved.'}
Write-Host "Published https://github.com/$repo/releases/tag/$tag"
