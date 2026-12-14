using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

[SupportedOSPlatform("windows")]
public static class LocalConfigurationRecovery {
    public const string ResetLoginSql="""
SET NOCOUNT ON;
IF ISNULL(IS_SRVROLEMEMBER(N'sysadmin'),0)<>1 THROW 51000,'Use a Windows account that is SQL sysadmin on this instance.',1;
IF ISNULL(CAST(SERVERPROPERTY(N'InstanceName') AS nvarchar(128)),N'')<>@instance
 OR CAST(SERVERPROPERTY(N'EngineEdition') AS int)<>4 THROW 51000,'Expected the dedicated PACKLABELLING Express instance.',1;
IF DB_NAME()<>N'PackLabelling' THROW 51000,'Unexpected database.',1;
IF NOT EXISTS(SELECT 1 FROM marking.station_settings WHERE id=1 AND station_id=@station AND schema_version=1)
 THROW 51000,'StationId differs from the existing database. Recovery stopped.',1;
IF NOT EXISTS(SELECT 1 FROM sys.server_principals WHERE name=N'packlabelling_service' AND type=N'S' AND is_disabled=0)
 THROW 51000,'The application SQL login is missing or disabled.',1;
IF EXISTS(SELECT 1 FROM sys.server_role_members WHERE member_principal_id=SUSER_ID(N'packlabelling_service'))
 OR EXISTS(SELECT 1 FROM sys.server_permissions WHERE grantee_principal_id=SUSER_ID(N'packlabelling_service') AND state IN('G','W') AND permission_name<>N'CONNECT SQL')
 OR EXISTS(SELECT 1 FROM sys.databases WHERE owner_sid=SUSER_SID(N'packlabelling_service'))
 THROW 51000,'Refusing to reset a privileged or database-owner login.',1;
IF EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND login_name=N'packlabelling_service')
 THROW 51000,'The application SQL login is in use. Stop the application first.',1;
DECLARE @ddl nvarchar(max)=N'ALTER LOGIN [packlabelling_service] WITH PASSWORD=N'''+REPLACE(@password,'''','''''')+N''''+
 CASE WHEN LOGINPROPERTY(N'packlabelling_service',N'IsLocked')=1 THEN N' UNLOCK' ELSE N'' END;
EXEC sys.sp_executesql @ddl;
""";
    public static async Task RestoreAsync(RegisteredApplicationSettings settings,WindowsRegistrySettings registry,CancellationToken ct) {
        WindowsRegistrySettings.RequireAdministrator();
        if(!settings.LocalDatabase.Server.Equals(@".\PACKLABELLING",StringComparison.OrdinalIgnoreCase)||!settings.LocalDatabase.Database.Equals("PackLabelling",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Восстановление предназначено для существующей локальной .\\PACKLABELLING / PackLabelling. Для другой базы задайте известные параметры подключения.");
        var admin=new SqlConnectionStringBuilder{DataSource=@".\PACKLABELLING",InitialCatalog="PackLabelling",IntegratedSecurity=true,TrustServerCertificate=true,ConnectTimeout=5,Pooling=false};
        await using var c=new SqlConnection(admin.ConnectionString);await c.OpenAsync(ct);
        using(var check=c.CreateCommand()) {
            check.CommandTimeout=5;check.CommandText="IF ISNULL(IS_SRVROLEMEMBER(N'sysadmin'),0)<>1 THROW 51000,'Use a Windows account that is SQL sysadmin on this instance.',1; SELECT 1";
            await check.ExecuteScalarAsync(ct);
        }
        string station=await RegistryApplicationConfigurationStore.ReadStationAsync(admin.ConnectionString,ct);
        var active=registry.Read();
        if(active is not null&&active.Application.StationId!=station)throw new InvalidDataException("StationId сохранённых настроек отличается от существующей базы. Перепривязка запрещена.");
        var pending=registry.Read(pending:true);
        string password=pending is not null&&pending.Application.StationId==station&&pending.LocalDatabase.Server.Equals(@".\PACKLABELLING",StringComparison.OrdinalIgnoreCase)&&pending.LocalDatabase.Database=="PackLabelling"&&pending.LocalDatabase.Login=="packlabelling_service"&&pending.LocalDatabase.Password.Length>=20?
            pending.LocalDatabase.Password:Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))+"aA1!";
        settings.LocalDatabase=new(){Server=@".\PACKLABELLING",Database="PackLabelling",Authentication="SqlPassword",Login="packlabelling_service",Password=password,AdditionalParameters="Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;Pooling=False"};
        settings.Application.StationId=station;settings.Application.Simulation=false;settings.Application.LocalSqlConnectionString=settings.LocalDatabase.Build();
        // Preserve the generated credential before changing SQL. Failed verification is resumable.
        registry.StageRecovery(settings);
        using(var reset=c.CreateCommand()) {
            reset.CommandTimeout=15;reset.CommandText=ResetLoginSql;
            reset.Parameters.AddWithValue("@instance","PACKLABELLING");reset.Parameters.AddWithValue("@station",station);reset.Parameters.AddWithValue("@password",password);
            await reset.ExecuteNonQueryAsync(ct);
        }
        await using(var app=new SqlConnection(settings.LocalDatabase.Build())) {
            await app.OpenAsync(ct);using var verify=app.CreateCommand();verify.CommandTimeout=5;
            verify.CommandText="""
SELECT IS_SRVROLEMEMBER('sysadmin') AS IsAdmin,IS_MEMBER('db_owner') AS IsOwner,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','INSERT') AS CanInsert,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','UPDATE') AS CanUpdate,
 HAS_PERMS_BY_NAME('marking.print_artifacts','OBJECT','UPDATE') AS CanReplace,
 HAS_PERMS_BY_NAME('marking.print_jobs','OBJECT','DELETE') AS CanDelete,
 HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE') AS CanDdl;
""";
            await using var reader=await verify.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct)||reader.GetInt32(0)!=0||reader.GetInt32(1)!=0||reader.GetInt32(2)!=1||reader.GetInt32(3)!=1||reader.GetInt32(4)!=0||reader.GetInt32(5)!=0||reader.GetInt32(6)!=0)
                throw new InvalidOperationException("Права SQL-логина отличаются от ограниченных прав приложения. Пароль сохранён в защищённых параметрах восстановления.");
        }
        using(var saved=c.CreateCommand()) {
            saved.CommandTimeout=5;saved.CommandText="IF OBJECT_ID(N'marking.equipment_settings',N'U') IS NOT NULL SELECT line_number,devices_json FROM marking.equipment_settings WHERE id=1";
            await using var reader=await saved.ExecuteReaderAsync(ct);
            if(reader.FieldCount>0&&await reader.ReadAsync(ct)) {
                var devices=JsonSerializer.Deserialize<DeviceAddress[]>(reader.GetString(1),WireJson.Options)??[];
                ImportAddresses(settings.Application,new(reader.GetInt32(0),devices));
            }
        }
        foreach(var line in settings.Application.Plcs.Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine)) {
            using var requests=c.CreateCommand();requests.CommandTimeout=5;
            string prefix=line.Id+"/",second=line.Role==PlcRole.PalletLine?PlcAreas.SecondId(line.Id)+"/":prefix;
            requests.CommandText="SELECT TOP(1) request_key FROM marking.requests WHERE LEFT(request_key,LEN(@prefix))=@prefix OR LEFT(request_key,LEN(@second))=@second ORDER BY updated_utc DESC";
            requests.Parameters.AddWithValue("@prefix",prefix);requests.Parameters.AddWithValue("@second",second);
            if(await requests.ExecuteScalarAsync(ct) is string key) {
                string begin=key.StartsWith(prefix,StringComparison.Ordinal)?prefix:second;int split=key.LastIndexOf('/');
                if(split>begin.Length&&uint.TryParse(key[(split+1)..],out _)) {
                    string epoch=key[begin.Length..split];
                    line.SequenceEpoch=line.Role==PlcRole.RollLine&&epoch.EndsWith("/pc",StringComparison.Ordinal)
                        ?epoch[..^3]:epoch;
                }
            }
        }
        registry.StageRecovery(settings);
    }
    public static void ImportAddresses(EquipmentOptions options,EquipmentConnectionSettings saved) {
        options.LineNumber=saved.LineNumber;
        foreach(var device in saved.Devices) {
            if(device.Kind==NetworkDeviceKind.Plc) {
                var plc=options.Plcs.SingleOrDefault(p=>p.Id==device.Id);if(plc is not null)plc.EndpointUrl=new UriBuilder("s7",device.IpAddress,device.Port).Uri.AbsoluteUri;
            } else {
                var marker=options.Markers.SingleOrDefault(m=>m.Id.ToString()==device.Id);if(marker is null)continue;
                if(device.Kind==NetworkDeviceKind.WindowsPrinter){marker.Transport="WindowsDriver";marker.WindowsPrinterName=device.IpAddress;}
                else{if(marker.Transport=="WindowsDriver")marker.Transport="Tcp";marker.Host=device.IpAddress;marker.Port=device.Port;}
            }
        }
    }
}
