# Portable prerelease only. Does not build, download or publish an installer.
param([Parameter(Mandatory=$true)][ValidateSet('Stage','Publish')][string]$Mode)
$ErrorActionPreference='Stop'
$repository=$env:GITHUB_REPOSITORY
$commit=$env:GITHUB_SHA
if($repository -cne 'paul62/PackLabelling-CSharp' -or !$env:GH_TOKEN -or !$env:GITHUB_RUN_ID -or $commit -cnotmatch '^[0-9a-f]{40}$' -or $env:GITHUB_REF -cne 'refs/heads/main') {
    throw 'The main-branch PackLabelling Actions context is required.'
}
$tag='bench-20261019-'+$commit.Substring(0,12)
$name='PackLabelling-'+$tag+'-Windows-x64.zip'
$directory=Join-Path (Get-Location) 'portable-bench'
New-Item -ItemType Directory -Force $directory | Out-Null
$zip=Join-Path $directory $name
$hashFile=$zip+'.sha256'
$receiptFile=Join-Path $directory 'bench-build.json'
function Assert-CurrentMain {
    $current=& gh api "repos/$repository/git/ref/heads/main" --jq '.object.sha'
    if($LASTEXITCODE -ne 0 -or $current -cne $commit){throw 'Main changed; refusing to publish a superseded build.'}
}
function Get-Draft {
    $json=& gh release view $tag --repo $repository --json isDraft,isPrerelease,targetCommitish,assets
    if($LASTEXITCODE -ne 0){throw 'Portable draft release is missing.'}
    $result=$json | ConvertFrom-Json
    if(!$result.isDraft -or !$result.isPrerelease -or $result.targetCommitish -cne $commit){throw 'Release is published or targets a different commit; refusing replacement.'}
    return $result
}
function Assert-Zip {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive=[IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $manifestEntry=$archive.GetEntry('SHA256SUMS.txt')
        if(!$manifestEntry){throw 'ZIP manifest is missing.'}
        $reader=[IO.StreamReader]::new($manifestEntry.Open())
        try {$manifest=$reader.ReadToEnd()} finally {$reader.Dispose()}
        $expected=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach($line in ($manifest -split "`r?`n")) {
            if(!$line.Trim()){continue}
            $parts=$line -split '  ',2
            if($parts.Count -ne 2 -or $parts[0] -cnotmatch '^[0-9a-f]{64}$' -or $parts[1] -match '(^/|(^|/)\.\.(/|$)|:|\\)' -or $expected.ContainsKey($parts[1])){throw 'Invalid ZIP manifest entry.'}
            $expected.Add($parts[1],$parts[0])
        }
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach($entry in $archive.Entries) {
            if(!$entry.Name){continue}
            if(!$seen.Add($entry.FullName)){throw 'Duplicate ZIP entry.'}
            if($entry.FullName -ceq 'SHA256SUMS.txt'){continue}
            if(!$expected.ContainsKey($entry.FullName)){throw ('Unlisted ZIP file: '+$entry.FullName)}
            $stream=$entry.Open(); $sha=[Security.Cryptography.SHA256]::Create()
            try {$digest=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant()} finally {$sha.Dispose();$stream.Dispose()}
            if($digest -cne $expected[$entry.FullName]){throw ('ZIP checksum mismatch: '+$entry.FullName)}
        }
        if($seen.Count -ne $expected.Count+1){throw 'ZIP is missing manifested files.'}
        foreach($required in @('START-TEST.html','START-TEST.md','Start-Demo.cmd','Setup-Local-Database.cmd','Service/PackLabelling.Service.exe','WinForms/PackLabelling.WinForms.exe','LabelConvert/PackLabelling.LabelConvert.exe','Service/appsettings.Probe.example.json','sql/010-local-equipment-settings.sql','plc/ApplicatorStation.scl')) {
            if(!$seen.Contains($required)){throw ('Required ZIP file is missing: '+$required)}
        }
    } finally {$archive.Dispose()}
}
Assert-CurrentMain
if($Mode -eq 'Stage') {
    $package=Join-Path (Get-Location) 'artifacts/Windows-x64'
    $info=Get-Content (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
    if($info.Commit -cne $commit -or !$info.SelfContained){throw 'Package source/runtime mismatch.'}
    $config=Get-Content (Join-Path $package 'Service/appsettings.json') -Raw | ConvertFrom-Json
    if(!$config.Simulation -or $config.ConnectionString -or $config.LocalSqlConnectionString){throw 'Package must have no live SQL credentials and default to simulation.'}
    if(Get-ChildItem $package -File -Recurse | Where-Object {$_.FullName -match '[/\\]LocalConfig[/\\]|database-credentials|Setup-x64\.exe$'}){throw 'Runtime configuration or installer leaked into the portable package.'}
    Compress-Archive -Path (Join-Path $package '*') -DestinationPath $zip -CompressionLevel Optimal
    Assert-Zip
    $digest=(Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($hashFile,($digest+'  '+$name+"`n"),[Text.UTF8Encoding]::new($false))
    [ordered]@{Commit=$commit;WorkflowRun=$env:GITHUB_RUN_ID;WorkflowUrl="https://github.com/$repository/actions/runs/$($env:GITHUB_RUN_ID)";Archive=$name;Sha256=$digest;SelfContained=$true;Installer=$false;ArchiveVerified=$true;WindowsPackageChecks='Passed before staging';DatabaseChecks='Required by the publication job; see workflow result';PhysicalHardwareTested=$false} | ConvertTo-Json | Set-Content $receiptFile -Encoding utf8
    Copy-Item (Join-Path $package 'START-TEST.html') (Join-Path $directory 'START-TEST.html')
    $existing=& gh release view $tag --repo $repository --json isDraft 2>$null
    if($LASTEXITCODE -eq 0){[void](Get-Draft)} else {
        $notes=Join-Path $directory 'release-notes.md'
        @"
Стендовый комплект Windows x64 без установщика и без дистрибутива SQL Server.

Распакуйте ZIP целиком и откройте START-TEST.html. Для первого просмотра запустите Start-Demo.cmd. Для локальной БД установите SQL Server Express отдельно и выполните Setup-Local-Database.cmd.

Включены: настройки номера линии и адресов в локальной БД, цикл подготовки/нанесения, смена партии по коду линии, MXL/PRN, блоки ПЛК и руководство. Нужны согласованные 30 узлов контракта OPC UA v3. Один настольный S7-1200 проверяется режимом --probe-plc без SQL и принтеров.

Исходный коммит: $commit. [Проверки Windows и двух SQL](https://github.com/$repository/actions/runs/$($env:GITHUB_RUN_ID)). Реальное оборудование этой сборкой в CI не проверялось. Прежние установщики не восстанавливаются.
"@ | Set-Content $notes -Encoding utf8
        & gh release create $tag --repo $repository --draft --prerelease --target $commit --title 'Стендовый ZIP 19.10.2026 — без установщика' --notes-file $notes
        if($LASTEXITCODE -ne 0){throw 'Draft creation failed.'}
    }
    & gh release upload $tag $zip $hashFile $receiptFile (Join-Path $directory 'START-TEST.html') --repo $repository --clobber
    if($LASTEXITCODE -ne 0){throw 'Portable asset upload failed; draft was preserved.'}
    Write-Host "Staged $tag; database job must also pass before publication."
} else {
    $draft=Get-Draft
    $names=@($name,($name+'.sha256'),'bench-build.json','START-TEST.html')
    if($draft.assets.Count -ne $names.Count -or @($draft.assets | Where-Object {$_.name -notin $names}).Count -ne 0){throw 'Unexpected portable release assets.'}
    & gh release download $tag --repo $repository --dir $directory
    if($LASTEXITCODE -ne 0){throw 'Staged asset verification download failed.'}
    $receipt=Get-Content $receiptFile -Raw | ConvertFrom-Json
    $digest=(Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $expectedHash=$digest+'  '+$name
    if($receipt.Commit -cne $commit -or $receipt.WorkflowRun -cne $env:GITHUB_RUN_ID -or $receipt.Sha256 -cne $digest -or $receipt.Installer -or !$receipt.ArchiveVerified -or (Get-Content $hashFile -Raw).Trim() -cne $expectedHash){throw 'Published asset receipt/checksum mismatch.'}
    Assert-Zip
    Assert-CurrentMain
    & gh release edit $tag --repo $repository --draft=false --prerelease --latest=false
    if($LASTEXITCODE -ne 0){throw 'Portable publication failed; inspect the draft.'}
    Write-Host "Published https://github.com/$repository/releases/tag/$tag"
}
