$ErrorActionPreference='Stop'
$repo=$env:GITHUB_REPOSITORY;$commit=$env:GITHUB_SHA
if($repo -cne 'paul62/PackLabelling-CSharp' -or $env:GITHUB_REF -cne 'refs/heads/feature/tabbed-ui-labeldata-qr-service' -or !$env:GH_TOKEN -or $commit -cnotmatch '^[0-9a-f]{40}$'){throw 'Expected the authorized form-test branch workflow.'}
$buildDate=[TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow,'Russian Standard Time')
$tag='form-test-'+$buildDate.ToString('yyyyMMdd')+'-'+$commit.Substring(0,12)
$name='PackLabelling-FormTest-'+$commit.Substring(0,12)+'-Windows-x64.zip'
$package=Join-Path (Get-Location) 'artifacts/FormTest'
$receipt=Get-Content (Join-Path $package 'form-test-build.json') -Raw | ConvertFrom-Json
if($receipt.Commit -cne $commit -or !$receipt.FormTestOnly){throw 'Form package commit/mode mismatch.'}
$manifest=@(Get-ChildItem $package -File -Recurse | Where-Object {$_.Name -cne 'SHA256SUMS.txt'} | Sort-Object FullName | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$_.FullName.Substring($package.Length+1).Replace('\','/')
})
$manifest | Set-Content (Join-Path $package 'SHA256SUMS.txt') -Encoding utf8
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $name -CompressionLevel Optimal
$zip=(Resolve-Path $name).Path;$hash=$name+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $hash),((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
$previewsName='PackLabelling-Previews-'+$commit.Substring(0,12)+'-1920x1000.zip'
$previewsDirectory=Join-Path (Get-Location) 'artifacts/FormPreviews'
$previewImages=@(Get-ChildItem $previewsDirectory -File -Filter '*.png' | Sort-Object Name)
if($previewImages.Count -ne 6){throw 'Expected six full-size tab previews.'}
$previewManifest=@($previewImages | ForEach-Object {'{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$_.Name})
$previewManifest | Set-Content (Join-Path $previewsDirectory 'SHA256SUMS.txt') -Encoding utf8
Compress-Archive -Path (Join-Path $previewsDirectory '*') -DestinationPath $previewsName -CompressionLevel Optimal
$previewsZip=(Resolve-Path $previewsName).Path
$previewsHash=$previewsName+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $previewsHash),((Get-FileHash $previewsZip -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$previewsName+"`n"),[Text.UTF8Encoding]::new($false))
$head=& gh api "repos/$repo/git/ref/heads/feature/tabbed-ui-labeldata-qr-service" --jq '.object.sha'
if($LASTEXITCODE -ne 0 -or $head -cne $commit){throw 'The branch changed before form publication.'}
& gh release create $tag --repo $repo --target $commit --draft --prerelease --title ('Только форма — вкладки и сервис '+$buildDate.ToString('dd.MM.yyyy')) --notes-file docs/form-test.md
if($LASTEXITCODE -ne 0){throw 'Form-test draft creation failed.'}
& gh release upload $tag $zip $hash $previewsZip $previewsHash --repo $repo
if($LASTEXITCODE -ne 0){throw 'Form-test upload failed; draft preserved.'}
$verify=Join-Path (Get-Location) 'verify-form-release'
& gh release download $tag --repo $repo --dir $verify
if($LASTEXITCODE -ne 0 -or (Get-FileHash (Join-Path $verify $name) -Algorithm SHA256).Hash -cne (Get-FileHash $zip -Algorithm SHA256).Hash){throw 'Downloaded form ZIP checksum differs.'}
if((Get-FileHash (Join-Path $verify $previewsName) -Algorithm SHA256).Hash -cne (Get-FileHash $previewsZip -Algorithm SHA256).Hash){throw 'Downloaded previews ZIP checksum differs.'}
$verifiedPreviews=Join-Path (Get-Location) 'verify-preview-files'
Expand-Archive -LiteralPath (Join-Path $verify $previewsName) -DestinationPath $verifiedPreviews
foreach($entry in $previewManifest){
    $parts=$entry -split '  ',2
    if((Get-FileHash (Join-Path $verifiedPreviews $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]){throw 'A downloaded preview image differs from its manifest.'}
}
Write-Host 'PASS: six downloaded full-size tab previews match their source checksums.'
$unpacked=Join-Path (Get-Location) 'verify-form-files'
Expand-Archive -LiteralPath (Join-Path $verify $name) -DestinationPath $unpacked
$entries=Get-Content (Join-Path $unpacked 'SHA256SUMS.txt')
foreach($entry in $entries) {
    $parts=$entry -split '  ',2
    if($parts.Count -ne 2 -or $parts[0] -cnotmatch '^[0-9a-f]{64}$' -or $parts[1] -match '(^/|(^|/)\.\.(/|$)|:)' -or (Get-FileHash (Join-Path $unpacked $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]){throw 'A downloaded form package file differs from its manifest.'}
}
if(@(Get-ChildItem $unpacked -File -Recurse).Count -ne $entries.Count+1){throw 'Unlisted files in the form package.'}
Write-Host 'PASS: downloaded ZIP and every internal file checksum verified.'
& gh release edit $tag --repo $repo --draft=false --prerelease --latest=false
if($LASTEXITCODE -ne 0){throw 'Form-test publication failed.'}
Write-Host "Published https://github.com/$repo/releases/tag/$tag"

