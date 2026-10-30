#requires -Version 5.1
param(
    [string]$ConfigPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Service/LocalConfig/appsettings.Local.json'),
    [string]$PlcConfig,
    [string]$PlcId,
    [ValidateRange(3,300)][int]$ProbeSeconds=8,
    [switch]$SkipRemote,
    [switch]$SkipPlc,
    [switch]$PromptOpcCredentials,
    [string]$ReportDirectory=(Join-Path (Split-Path -Parent $PSScriptRoot) 'ConnectionReports')
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$exe=Join-Path $root 'Service/PackLabelling.Service.exe'
if(!(Test-Path -LiteralPath $exe)){throw 'Unpack the complete Windows connection-test ZIP.'}
if(!(Test-Path -LiteralPath $ConfigPath)){throw 'Run Setup-Local-Database.cmd first, or supply -ConfigPath pointing to its protected appsettings.Local.json.'}
if($SkipPlc -and ($PlcId -or $PlcConfig -or $PromptOpcCredentials)){throw '-SkipPlc cannot be combined with PLC arguments.'}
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
$previous=@{}
$result=1
try {
    if($PromptOpcCredentials) {
        $source=if($PlcConfig){$PlcConfig}else{$config}
        $settings=Get-Content -LiteralPath $source -Raw | ConvertFrom-Json
        $targets=@($settings.Plcs | Where-Object {(!$PlcId -or $_.Id -ceq $PlcId) -and $_.Authentication -eq 'UserName'})
        if($targets.Count -eq 0){throw 'No selected PLC uses UserName authentication.'}
        $credential=Get-Credential -Message 'OPC UA user for the selected bench PLC; credentials are passed only to this child process.'
        if(!$credential){throw 'OPC UA credential entry cancelled.'}
        foreach($plc in $targets) {
            foreach($name in @($plc.UserEnvironment,$plc.PasswordEnvironment)) {
                if(!$name){throw 'Configure UserEnvironment and PasswordEnvironment.'}
                if(!$previous.ContainsKey($name)){$previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
            }
            [Environment]::SetEnvironmentVariable($plc.UserEnvironment,$credential.UserName,'Process')
            [Environment]::SetEnvironmentVariable($plc.PasswordEnvironment,$credential.GetNetworkCredential().Password,'Process')
        }
    }
    & $exe @arguments
    $result=$LASTEXITCODE
} finally {
    foreach($name in $previous.Keys){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}
}
Write-Host ('Connection report: '+$report)
exit $result
