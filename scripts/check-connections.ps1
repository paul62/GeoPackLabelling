#requires -Version 5.1
param(
    [string]$ConfigPath='',
    [string]$PlcConfig,
    [string]$PlcId,
    [ValidateRange(3,300)][int]$ProbeSeconds=8,
    [switch]$SkipRemote,
    [switch]$SkipPlc,
    [string]$ReportDirectory=''
)
$ErrorActionPreference='Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$root=Split-Path -Parent $PSScriptRoot
if(!$ReportDirectory){$ReportDirectory=Join-Path $root 'ConnectionReports'}
$explicitConfig=$PSBoundParameters.ContainsKey('ConfigPath')
if(!$ConfigPath){$ConfigPath=Join-Path $root 'Service/LocalConfig/appsettings.Local.json'}
$registryConfigured=$false
if(!$explicitConfig) {
    $regRoot=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
    try {$reg=$regRoot.OpenSubKey('SOFTWARE\PackLabelling\Configuration');try{if($reg -and $reg.GetValue('Active')){$registryConfigured=$true}}finally{if($reg){$reg.Dispose()}}} finally{$regRoot.Dispose()}
}
$exe=Join-Path $root 'Service/PackLabelling.Service.exe'
if(!(Test-Path -LiteralPath $exe)){throw 'Unpack the complete Windows connection-test ZIP.'}
if(!$registryConfigured -and !(Test-Path -LiteralPath $ConfigPath)){throw 'Open the administrator Settings tab to configure or recover the local database, or supply an existing -ConfigPath.'}
if($SkipPlc -and ($PlcId -or $PlcConfig)){throw '-SkipPlc cannot be combined with PLC arguments.'}
$service=Get-Service -Name 'PackLabelling.Equipment' -ErrorAction SilentlyContinue
if($service -and $service.Status -eq 'Running'){throw 'Stop PackLabelling.Equipment before the standalone connection check. The script does not stop a running installation.'}
$arguments=@('--check-connections','--probe-seconds',[string]$ProbeSeconds)
if(!$registryConfigured){$config=(Resolve-Path -LiteralPath $ConfigPath).Path;$arguments+=@('--config',$config)}
if($PlcConfig){$arguments+=@('--plc-config',(Resolve-Path -LiteralPath $PlcConfig).Path)}
if($PlcId){$arguments+=@('--plc-id',$PlcId)}
if($SkipRemote){$arguments+='--skip-remote'}
if($SkipPlc){$arguments+='--skip-plc'}
New-Item -ItemType Directory -Force $ReportDirectory | Out-Null
$report=Join-Path ([IO.Path]::GetFullPath($ReportDirectory)) ('ConnectionReport-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'.json')
$arguments+=@('--connection-report',$report)
& $exe @arguments
$result=$LASTEXITCODE
Write-Host ('Connection report: '+$report)
exit $result
