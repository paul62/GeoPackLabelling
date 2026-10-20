$ErrorActionPreference='Stop'
$repo=$env:GITHUB_REPOSITORY;$commit=$env:GITHUB_SHA
if($repo -cne 'paul62/PackLabelling-CSharp' -or $env:GITHUB_REF -cne 'refs/heads/feature/tabbed-ui-labeldata-qr-service' -or !$env:GH_TOKEN -or $commit -cnotmatch '^[0-9a-f]{40}$'){throw 'Expected the authorized form-test branch workflow.'}
$tag='form-test-20261020-'+$commit.Substring(0,12)
$name='PackLabelling-FormTest-'+$commit.Substring(0,12)+'-Windows-x64.zip'
$package=Join-Path (Get-Location) 'artifacts/FormTest'
$receipt=Get-Content (Join-Path $package 'form-test-build.json') -Raw | ConvertFrom-Json
if($receipt.Commit -cne $commit -or !$receipt.FormTestOnly){throw 'Form package commit/mode mismatch.'}
Get-ChildItem $package -File -Recurse | Sort-Object FullName | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$_.FullName.Substring($package.Length+1).Replace('\','/')
} | Set-Content (Join-Path $package 'SHA256SUMS.txt') -Encoding utf8
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $name -CompressionLevel Optimal
$zip=(Resolve-Path $name).Path;$hash=$name+'.sha256'
[IO.File]::WriteAllText((Join-Path (Get-Location) $hash),((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
$head=& gh api "repos/$repo/git/ref/heads/feature/tabbed-ui-labeldata-qr-service" --jq '.object.sha'
if($LASTEXITCODE -ne 0 -or $head -cne $commit){throw 'The branch changed before form publication.'}
& gh release create $tag --repo $repo --target $commit --draft --prerelease --title 'Только форма — проверка вкладок 20.10.2026' --notes-file docs/form-test.md
if($LASTEXITCODE -ne 0){throw 'Form-test draft creation failed.'}
& gh release upload $tag $zip $hash --repo $repo
if($LASTEXITCODE -ne 0){throw 'Form-test upload failed; draft preserved.'}
$verify=Join-Path (Get-Location) 'verify-form-release'
& gh release download $tag --repo $repo --dir $verify
if($LASTEXITCODE -ne 0 -or (Get-FileHash (Join-Path $verify $name) -Algorithm SHA256).Hash -cne (Get-FileHash $zip -Algorithm SHA256).Hash){throw 'Downloaded form ZIP checksum differs.'}
& gh release edit $tag --repo $repo --draft=false --prerelease --latest=false
if($LASTEXITCODE -ne 0){throw 'Form-test publication failed.'}
Write-Host "Published https://github.com/$repo/releases/tag/$tag"
