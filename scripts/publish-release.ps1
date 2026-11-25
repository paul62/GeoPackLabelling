# Run only by the validated main-branch GitHub Actions release job.
$ErrorActionPreference='Stop'
$repository=$env:GITHUB_REPOSITORY
if (!$env:GH_TOKEN -or !$repository -or !$env:GITHUB_SHA -or !$env:GITHUB_RUN_ID) { throw 'GitHub Actions release context is required.' }
$spec=Get-Content release.json -Raw | ConvertFrom-Json
$tag=$spec.tag
if ($tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid release tag.' }
$package=Join-Path (Get-Location) 'release-package'
& gh run download $env:GITHUB_RUN_ID --repo $repository --name PackLabelling-Windows-x64 --dir $package
if ($LASTEXITCODE -ne 0) { throw 'Validated Windows artifact download failed.' }
$info=Get-Content (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
if ($info.Commit -cne $env:GITHUB_SHA -or !$info.SelfContained) { throw 'Artifact commit/runtime mismatch.' }
$manifest=Get-Content (Join-Path $package 'SHA256SUMS.txt')
foreach ($line in $manifest) {
    $parts=$line -split '  ',2
    if ($parts.Count -ne 2 -or $parts[1] -match '(^/|(^|/)\.\.(/|$)|:)') { throw 'Invalid package manifest.' }
    if ((Get-FileHash (Join-Path $package $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant() -cne $parts[0]) { throw 'Package file checksum mismatch.' }
}
$name='PackLabelling-'+$tag+'-Windows-x64.zip'
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $name -CompressionLevel Optimal
$digest=(Get-FileHash $name -Algorithm SHA256).Hash.ToLowerInvariant()
$hashFile=$name+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $hashFile),($digest+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
$installerDirectory=Join-Path (Get-Location) 'validated-installer'
& gh run download $env:GITHUB_RUN_ID --repo $repository --name PackLabelling-Offline-Installer-Validated --dir $installerDirectory
if ($LASTEXITCODE -ne 0) { throw 'Validated offline installer artifact download failed.' }
$setup=Join-Path $installerDirectory ('PackLabelling-'+$tag+'-Setup-x64.exe')
$setupInfo=Get-Content ($setup+'.build.json') -Raw | ConvertFrom-Json
$setupTest=Get-Content (Join-Path $installerDirectory 'installer-test-summary.json') -Raw | ConvertFrom-Json
$setupDigest=(Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
if ($setupInfo.Commit -cne $env:GITHUB_SHA -or $setupTest.Commit -cne $env:GITHUB_SHA -or !$setupTest.Passed -or !$setupInfo.Offline -or $setupInfo.SetupSha256 -cne $setupDigest -or $setupTest.SetupSha256 -cne $setupDigest) { throw 'Offline installer validation/commit/checksum mismatch.' }
$currentHead=& gh api "repos/$repository/git/ref/heads/main" --jq '.object.sha'
if ($LASTEXITCODE -ne 0 -or $currentHead -cne $env:GITHUB_SHA) { throw 'This release build was superseded by a newer main commit; refusing publication.' }
$existing=& gh release view $tag --repo $repository --json isDraft,targetCommitish 2>$null
if ($LASTEXITCODE -eq 0) {
    if (!(($existing | ConvertFrom-Json).isDraft)) { throw 'Release is already published; choose a new version.' }
    if (($existing | ConvertFrom-Json).targetCommitish -cne $env:GITHUB_SHA) { throw 'Existing draft targets another commit.' }
} else {
    $arguments=@('release','create',$tag,'--repo',$repository,'--draft','--target',$env:GITHUB_SHA,'--title',$spec.title,'--notes-file',('docs/release-'+$tag+'.md'))
    if ($spec.prerelease) { $arguments+='--prerelease' }
    & gh @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Draft release creation failed.' }
}
& gh release upload $tag $name $hashFile $setup ($setup+'.sha256') ($setup+'.build.json') --repo $repository --clobber
if ($LASTEXITCODE -ne 0) { throw 'Release asset upload failed; draft was preserved.' }
& gh release edit $tag --repo $repository --draft=false
if ($LASTEXITCODE -ne 0) { throw 'Release publication failed; inspect the draft.' }
Write-Host "Published https://github.com/$repository/releases/tag/$tag"


