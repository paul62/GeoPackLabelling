# Verify actual Windows ACLs, including a token without the audit privilege.
param(
    [string]$ConfigScriptPath=(Join-Path $PSScriptRoot 'local-config.ps1'),
    [switch]$WithoutSecurityPrivilege
)
$ErrorActionPreference='Stop'
if($WithoutSecurityPrivilege) {
    # The privilege is removed only from this disposable child process.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class PackLabellingAclTestToken {
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool LookupPrivilegeValue(string system,string name,out Luid luid);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool AdjustTokenPrivileges(IntPtr token,bool disableAll,ref TokenPrivileges privileges,uint size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    public static void RemoveAuditPrivilege() {
        IntPtr token;
        if(!OpenProcessToken(GetCurrentProcess(),0x28,out token))throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            Luid luid;
            if(!LookupPrivilegeValue(null,"SeSecurityPrivilege",out luid))throw new Win32Exception(Marshal.GetLastWin32Error());
            var privileges=new TokenPrivileges{Count=1,Luid=luid,Attributes=4};
            if(!AdjustTokenPrivileges(token,false,ref privileges,0,IntPtr.Zero,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
            int error=Marshal.GetLastWin32Error();
            if(error!=0&&error!=1300)throw new Win32Exception(error);
        } finally {CloseHandle(token);}
    }
}
'@
    [PackLabellingAclTestToken]::RemoveAuditPrivilege()
    $privileges=& whoami.exe /priv /fo csv /nh
    if($LASTEXITCODE -ne 0 -or ($privileges -match 'SeSecurityPrivilege')){throw 'The child token still contains SeSecurityPrivilege.'}
} else {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -ConfigScriptPath $ConfigScriptPath -WithoutSecurityPrivilege
    if($LASTEXITCODE -ne 0){throw 'Protected configuration failed without SeSecurityPrivilege.'}
}
. $ConfigScriptPath
$directory=Join-Path ([IO.Path]::GetTempPath()) ('PackLabelling-config-'+[guid]::NewGuid())
try {
    New-Item -ItemType Directory $directory | Out-Null
    $source=Join-Path $directory 'source.json'
    [IO.File]::WriteAllText($source,'{"Simulation":true,"StationId":"before","LocalSqlConnectionString":"","Plcs":[{"Id":"preserve"}]}')
    $destination=Join-Path $directory 'LocalConfig/appsettings.Local.json'
    $protectedDirectory=Split-Path -Parent $destination
    New-Item -ItemType Directory $protectedDirectory | Out-Null
    $originalAcl=Get-Acl $protectedDirectory
    $originalOwner=$originalAcl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    $originalGroup=$originalAcl.GetGroup([Security.Principal.SecurityIdentifier]).Value
    $secret='Server=.\PACKLABELLING;Database=PackLabelling;Password="O''Brian;\"X"'
    Write-PackLabellingLocalConfig -SourceConfig $source -DestinationConfig $destination -StationId 'check-01' -ConnectionString $secret
    $config=Get-Content $destination -Raw | ConvertFrom-Json
    if (!$config.Simulation -or $config.StationId -ne 'check-01' -or $config.LocalSqlConnectionString -cne $secret -or $config.Plcs[0].Id -ne 'preserve') { throw 'Configuration round trip failed.' }
    $acl=Get-Acl (Split-Path -Parent $destination)
    if (!$acl.AreAccessRulesProtected) { throw 'Directory inherited public access.' }
    if($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne $originalOwner -or $acl.GetGroup([Security.Principal.SecurityIdentifier]).Value -ne $originalGroup){throw 'Configuration setup changed the directory owner/group.'}
    $allowed=@([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
    foreach ($file in @((Split-Path -Parent $destination),$destination)) {
        foreach ($rule in (Get-Acl $file).Access) {
            $sid=$rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
            if ($rule.AccessControlType -eq 'Allow' -and $sid -notin $allowed) { throw 'Unexpected configuration reader.' }
        }
    }
    Write-PackLabellingLocalConfig -SourceConfig $destination -DestinationConfig $destination -StationId 'check-01' -ConnectionString $secret
    if ((Get-ChildItem (Split-Path -Parent $destination) -Filter 'backup-*.json').Count -ne 1) { throw 'Repeat did not preserve configuration backup.' }
    Write-Host ('PASS: Windows protected local config, exact JSON/password round trip, preserved hardware and repeat backup; audit privilege removed='+$WithoutSecurityPrivilege)
} finally { if (Test-Path $directory) { Remove-Item $directory -Recurse -Force } }
