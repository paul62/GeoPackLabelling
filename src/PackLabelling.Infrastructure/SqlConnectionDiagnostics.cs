using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed record LocalSqlConnectionReport(long ArticleRows,int ArticleColumns,StoredEquipmentSettings? Settings);

// Deliberately bypasses LocalSqlRepository.OpenAsync: that method can INSERT a
// station identity. A connection test must never initialize or reassign a database.
public static class SqlConnectionDiagnostics {
    public static async Task<DatabaseConnectionChecks> CheckConnectionsAsync(Func<string> local,Func<string> remote,CancellationToken ct,string? stationId=null) {
        var results=await Task.WhenAll(CheckAsync(local,ct,true,stationId),CheckAsync(remote,ct,false,null));
        return new(results[0],results[1]);
    }
    private static async Task<DatabaseConnectionCheck> CheckAsync(Func<string> connectionString,CancellationToken ct,bool local,string? stationId) {
        string password="";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try {
            string value=connectionString();
            if(string.IsNullOrWhiteSpace(value))return new(false,"Подключение не настроено.");
            var builder=new SqlConnectionStringBuilder(value){ConnectTimeout=3,PersistSecurityInfo=false,
                ApplicationName="PackLabelling.ConnectionCheck"};
            password=builder.Password;
            await using var connection=new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            if(local) {
                string? error=await ReadLocalSchemaErrorAsync(connection,timeout.Token);
                if(error is not null)return new(false,error);
                using var identity=new SqlCommand("SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1",connection);
                string? stored=await identity.ExecuteScalarAsync(timeout.Token) as string;
                if(stored is null)return new(false,"В marking.station_settings отсутствует идентификатор станции или версия схемы не поддерживается.");
                if(stationId is not (null or "" or "station-unconfigured" or "REPLACE_WITH_UNIQUE_PC_ID")&&stored!=stationId)
                    return new(false,"StationId в настройках отличается от StationId в локальной базе.");
            }
            return new(true);
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) {
            return new(false,"Истекло время подключения.");
        } catch(Exception ex) when(ex is SqlException or ArgumentException or InvalidOperationException or NotSupportedException) {
            string message=password.Length==0?ex.Message:ex.Message.Replace(password,"[скрыто]",StringComparison.Ordinal);
            return new(false,message);
        }
    }

    internal static async Task<string?> ReadLocalSchemaErrorAsync(SqlConnection connection,CancellationToken ct) {
        using var command=new SqlCommand(@"SELECT CASE
WHEN OBJECT_ID(N'marking.station_settings',N'U') IS NULL THEN N'marking.station_settings'
WHEN OBJECT_ID(N'marking.print_jobs',N'U') IS NULL THEN N'marking.print_jobs'
WHEN OBJECT_ID(N'marking.reserve_print_qr',N'P') IS NULL THEN N'marking.reserve_print_qr'
WHEN OBJECT_ID(N'marking.requests',N'U') IS NULL THEN N'marking.requests'
WHEN COL_LENGTH(N'marking.requests',N'unit_identity') IS NULL THEN N'marking.requests.unit_identity'
WHEN OBJECT_ID(N'marking.winder_offers',N'U') IS NULL THEN N'marking.winder_offers'
WHEN OBJECT_ID(N'marking.product_cache',N'U') IS NULL THEN N'marking.product_cache'
WHEN OBJECT_ID(N'marking.unit_cache',N'U') IS NULL THEN N'marking.unit_cache'
WHEN OBJECT_ID(N'marking.print_artifacts',N'U') IS NULL THEN N'marking.print_artifacts'
WHEN OBJECT_ID(N'marking.batches',N'U') IS NULL THEN N'marking.batches'
WHEN OBJECT_ID(N'marking.job_sequence',N'SO') IS NULL THEN N'marking.job_sequence'
WHEN OBJECT_ID(N'dbo.LabelData',N'U') IS NULL THEN N'dbo.LabelData'
WHEN COL_LENGTH(N'dbo.LabelData',N'PalletLabelTemplate') IS NULL THEN N'dbo.LabelData.PalletLabelTemplate'
END",connection){CommandTimeout=5};
        if(await command.ExecuteScalarAsync(ct) is string missing)
            return "Объект отсутствует или недоступен: "+missing+".";
        command.CommandText=@"SELECT CASE WHEN state<>0 THEN N'Локальная база недоступна.'
WHEN is_read_only=1 THEN N'Локальная база доступна только для чтения.'
WHEN delayed_durability<>0 THEN N'В локальной базе включена отложенная фиксация (DELAYED_DURABILITY).'
END FROM sys.databases WHERE database_id=DB_ID()";
        return await command.ExecuteScalarAsync(ct) as string;
    }

    public static async Task<LocalSqlConnectionReport> ReadLocalAsync(string connectionString,string stationId,CancellationToken ct) {
        new EquipmentOptions{StationId=stationId}.ValidateStationIdentity();
        await using var validateHost=new LocalSqlRepository(connectionString,stationId,48);
        var builder=new SqlConnectionStringBuilder(connectionString){ConnectTimeout=3,PersistSecurityInfo=false,
            ApplicationName="PackLabelling.ConnectionCheck",MultipleActiveResultSets=false};
        await using var connection=new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        using(var schema=new SqlCommand(@"SELECT CASE WHEN
OBJECT_ID(N'marking.station_settings',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.equipment_settings',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.product_cache',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.unit_cache',N'U') IS NOT NULL AND
COL_LENGTH(N'marking.requests',N'unit_identity') IS NOT NULL AND
OBJECT_ID(N'marking.winder_offers',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.print_jobs',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.print_artifacts',N'U') IS NOT NULL AND
OBJECT_ID(N'marking.batches',N'U') IS NOT NULL AND
OBJECT_ID(N'dbo.LabelData',N'U') IS NOT NULL AND
COL_LENGTH(N'dbo.LabelData',N'QRErrorCorrection') IS NOT NULL AND
EXISTS(SELECT 1 FROM sys.sequences WHERE object_id=OBJECT_ID(N'marking.job_sequence'))
THEN 1 ELSE 0 END",connection){CommandTimeout=5}) {
            if(Convert.ToInt32(await schema.ExecuteScalarAsync(ct))!=1)
                throw new InvalidDataException("Локальная схема отсутствует/неполна. Выполните Setup-Local-Database.cmd.");
        }
        using(var identity=new SqlCommand("SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1",connection){CommandTimeout=5}) {
            string? stored=await identity.ExecuteScalarAsync(ct) as string;
            if(stored is null)throw new InvalidDataException("Станция не инициализирована. Выполните Setup-Local-Database.cmd; диагностика не создаёт StationId.");
            if(stored!=stationId)throw new InvalidOperationException("StationId конфигурации не совпадает с локальной БД. Диагностика не меняет владельца БД.");
        }
        int columns;
        using(var fields=new SqlCommand("SELECT TOP(0) * FROM dbo.LabelData",connection){CommandTimeout=5}) {
            await using var reader=await fields.ExecuteReaderAsync(ct);
            var names=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] expected=ErpArticleColumns.Local.Select(x=>x.Name).Concat(["cached_utc","local_fields"]).ToArray();
            string[] missing=expected.Where(x=>!names.Contains(x)).ToArray();
            if(missing.Length>0)throw new InvalidDataException("В dbo.LabelData отсутствуют поля: "+string.Join(", ",missing));
            columns=reader.FieldCount;
        }
        long rows;
        using(var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.LabelData",connection){CommandTimeout=5})
            rows=Convert.ToInt64(await count.ExecuteScalarAsync(ct));
        StoredEquipmentSettings? saved=null;
        using(var settings=new SqlCommand("SELECT line_number,devices_json,revision,updated_utc FROM marking.equipment_settings WHERE id=1",connection){CommandTimeout=5}) {
            await using var reader=await settings.ExecuteReaderAsync(ct);
            if(await reader.ReadAsync(ct)) {
                var devices=JsonSerializer.Deserialize<DeviceAddress[]>(reader.GetString(1),WireJson.Options)
                    ??throw new InvalidDataException("В БД повреждены адреса оборудования.");
                saved=new(reader.GetInt64(2),new(reader.GetInt32(0),devices),
                    new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(3),DateTimeKind.Utc)));
            }
        }
        return new(rows,columns,saved);
    }
}
