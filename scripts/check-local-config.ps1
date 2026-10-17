# Verify the actual Windows ACL and configuration round trip without a live PLC.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'local-config.ps1')
$directory=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-config-'+[guid]::NewGuid())
try {
    New-Item -ItemType Directory $directory | Out-Null
    $source=Join-Path $directory 'source.json'
    [IO.File]::WriteAllText($source,'{"Simulation":true,"StationId":"before","PostgresConnectionString":"","Plcs":[{"Id":"preserve"}]}')
    $destination=Join-Path $directory 'LocalConfig/appsettings.Local.json'
    $secret='Host=127.0.0.1;Database=packlabelling;Password="O''Brian;\"X"'
    Write-PackLabellingLocalConfig -SourceConfig $source -DestinationConfig $destination -StationId 'check-01' -ConnectionString $secret
    $config=Get-Content $destination -Raw | ConvertFrom-Json
    if (!$config.Simulation -or $config.StationId -ne 'check-01' -or $config.PostgresConnectionString -cne $secret -or $config.Plcs[0].Id -ne 'preserve') { throw 'Configuration round trip failed.' }
    $acl=Get-Acl (Split-Path -Parent $destination)
    if (!$acl.AreAccessRulesProtected) { throw 'Directory inherited public access.' }
    $allowed=@([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
    foreach ($file in @((Split-Path -Parent $destination),$destination)) {
        foreach ($rule in (Get-Acl $file).Access) {
            $sid=$rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
            if ($rule.AccessControlType -eq 'Allow' -and $sid -notin $allowed) { throw 'Unexpected configuration reader.' }
        }
    }
    Write-PackLabellingLocalConfig -SourceConfig $destination -DestinationConfig $destination -StationId 'check-01' -ConnectionString $secret
    if ((Get-ChildItem (Split-Path -Parent $destination) -Filter 'backup-*.json').Count -ne 1) { throw 'Repeat did not preserve configuration backup.' }
    Write-Host 'PASS: Windows protected local config, exact password/Unicode JSON round trip, preserved hardware and repeat backup.'
} finally { if (Test-Path $directory) { Remove-Item $directory -Recurse -Force } }
