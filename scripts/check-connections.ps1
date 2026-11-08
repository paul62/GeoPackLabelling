#requires -Version 5.1
param(
    [string]$ConfigPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Service/LocalConfig/appsettings.Local.json'),
    [string]$PlcConfig,
    [string]$PlcId,
    [ValidateRange(3,300)][int]$ProbeSeconds=8,
    [switch]$SkipRemote,
    [switch]$SkipPlc,
    [string]$ReportDirectory=(Join-Path (Split-Path -Parent $PSScriptRoot) 'ConnectionReports')
)
$ErrorActionPreference='Stop'
# Match native-process decoding and the console without changing system locale.
$consoleUtf8=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$consoleUtf8
[Console]::OutputEncoding=$consoleUtf8
$OutputEncoding=$consoleUtf8
$root=Split-Path -Parent $PSScriptRoot
$exe=Join-Path $root 'Service/PackLabelling.Service.exe'
if(!(Test-Path -LiteralPath $exe)){throw 'Unpack the complete Windows connection-test ZIP.'}
if(!(Test-Path -LiteralPath $ConfigPath)){throw 'Run Setup-Local-Database.cmd first, or supply -ConfigPath pointing to its protected appsettings.Local.json.'}
if($SkipPlc -and ($PlcId -or $PlcConfig)){throw '-SkipPlc cannot be combined with PLC arguments.'}
$service=Get-Service -Name 'PackLabelling.Equipment' -ErrorAction SilentlyContinue
if($service -and $service.Status -eq 'Running'){throw 'Stop PackLabelling.Equipment before the standalone connection check. The script does not stop a running installation.'}
$config=(Resolve-Path -LiteralPath $ConfigPath).Path
$arguments=@('--check-connections','--config',$config,'--probe-seconds',[string]$ProbeSeconds)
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
