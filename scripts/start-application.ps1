#requires -Version 5.1
$ErrorActionPreference='Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$root=Split-Path -Parent $PSScriptRoot
$serviceExe=Join-Path $root 'Service/PackLabelling.Service.exe'
$uiExe=Join-Path $root 'WinForms/PackLabelling.WinForms.exe'
$config=Join-Path $root 'Service/LocalConfig/appsettings.Local.json'
if(!(Test-Path -LiteralPath $serviceExe)-or !(Test-Path -LiteralPath $uiExe)){throw 'Unpack the complete release ZIP.'}
$registryConfigured=$false
try {
    $registryRoot=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
    $registryConfig=$registryRoot.OpenSubKey('SOFTWARE\PackLabelling\Configuration')
    try {if($registryConfig -and $registryConfig.GetValue('Active')){$registryConfigured=$true}} finally {if($registryConfig){$registryConfig.Dispose()};$registryRoot.Dispose()}
} catch [UnauthorizedAccessException] { }
$service=Get-Service 'PackLabelling.Equipment' -ErrorAction SilentlyContinue
$openSettings=$false
if($service) {
    if($service.Status -ne 'Running'){$openSettings=$true}
} elseif(!(Get-Process -Name 'PackLabelling.Service' -ErrorAction SilentlyContinue)) {
    if($registryConfigured){Start-Process -FilePath $serviceExe -WorkingDirectory (Split-Path $serviceExe)}
    elseif(Test-Path -LiteralPath $config){Start-Process -FilePath $serviceExe -ArgumentList @('--config',('"'+$config+'"')) -WorkingDirectory (Split-Path $serviceExe)}
    else{$openSettings=$true}
}
if($openSettings){Start-Process -FilePath $uiExe -ArgumentList '--open-settings' -WorkingDirectory (Split-Path $uiExe)}
else{Start-Process -FilePath $uiExe -WorkingDirectory (Split-Path $uiExe)}
