# Windows configuration writer shared by setup and its NTFS integration check.
function Write-PackLabellingLocalConfig {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SourceConfig,[Parameter(Mandatory)][string]$DestinationConfig,
        [Parameter(Mandatory)][string]$StationId,[Parameter(Mandatory)][string]$ConnectionString)
    if ($env:OS -ne 'Windows_NT') { throw 'Protected local configuration requires Windows.' }
    $destination = [IO.Path]::GetFullPath($DestinationConfig)
    $directory = Split-Path -Parent $destination
    if ((Split-Path -Leaf $directory) -ne 'LocalConfig' -or [IO.Path]::GetExtension($destination) -ne '.json') { throw 'Use a JSON file inside a dedicated LocalConfig directory.' }
    if ($destination.StartsWith('\\')) { throw 'Use a local NTFS/ReFS configuration directory.' }
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($destination))
    if ($drive.DriveFormat -notin @('NTFS','ReFS')) { throw 'Configuration storage must support Windows ACLs (NTFS/ReFS).' }
    $config = [IO.File]::ReadAllText((Resolve-Path $SourceConfig).Path) | ConvertFrom-Json
    if ($null -eq $config) { throw 'Source configuration is empty.' }
    if ($config.PSObject.Properties.Name -contains 'PostgresConnectionString') { $config.PSObject.Properties.Remove('PostgresConnectionString') }
    $config | Add-Member NoteProperty StationId $StationId -Force
    $config | Add-Member NoteProperty LocalSqlConnectionString $ConnectionString -Force
    New-Item -ItemType Directory -Force $directory | Out-Null
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    $current = [Security.Principal.WindowsIdentity]::GetCurrent().User
    foreach ($identity in @($current, [Security.Principal.SecurityIdentifier]::new('S-1-5-18'), [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))) {
        $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity,'FullControl','ContainerInherit, ObjectInherit','None','Allow')
        $acl.AddAccessRule($rule)
    }
    # Persist only the DACL changed above. Set-Acl can also try to write the SACL,
    # which requires SeSecurityPrivilege on an already protected directory.
    if ($PSVersionTable.PSEdition -eq 'Core') {
        [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($directory),$acl)
    } else {
        [IO.Directory]::SetAccessControl($directory,$acl)
    }
    if (Test-Path -LiteralPath $destination) {
        $backup = Join-Path $directory ('backup-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fffffff') + '.json')
        Copy-Item -LiteralPath $destination -Destination $backup
    }
    $temporary = Join-Path $directory ('setup-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temporary,($config | ConvertTo-Json -Depth 40),[Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temporary -Destination $destination -Force
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
    Write-Host ('Protected configuration: ' + $destination)
}
