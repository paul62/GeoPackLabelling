using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository : IEquipmentSettingsStore {
    private static async Task RequireEquipmentSettingsSchemaAsync(SqlConnection c,CancellationToken ct) {
        using var q=Command(c,"SELECT OBJECT_ID(N'marking.equipment_settings',N'U')");
        if(await q.ExecuteScalarAsync(ct) is null or DBNull)throw new EquipmentSettingsSchemaException();
    }
    public async Task<StoredEquipmentSettings?> ReadEquipmentSettingsAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);await RequireEquipmentSettingsSchemaAsync(c,ct);
        using var q=Command(c,"SELECT line_number,devices_json,revision,updated_utc FROM marking.equipment_settings WHERE id=1");
        await using var reader=await q.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct))return null;
        var devices=JsonSerializer.Deserialize<DeviceAddress[]>(reader.GetString(1),WireJson.Options)??throw new InvalidDataException("В локальной БД повреждён список адресов оборудования.");
        return new(reader.GetInt64(2),new(reader.GetInt32(0),devices),new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(3),DateTimeKind.Utc)));
    }
    public async Task<StoredEquipmentSettings> SaveEquipmentSettingsAsync(EquipmentConnectionSettings values,long expectedRevision,CancellationToken ct) {
        if(expectedRevision<0 || values.LineNumber is <1 or >999999 || values.Devices is null || values.Devices.Length is <1 or >32)
            throw new ArgumentException("Некорректные настройки линии.");
        string json=JsonSerializer.Serialize(values.Devices,WireJson.Options);
        if(json.Length>65536)throw new ArgumentException("Список адресов оборудования слишком большой.");
        await using var c=await OpenAsync(ct);await RequireEquipmentSettingsSchemaAsync(c,ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        long current;
        using(var read=Command(c,"SELECT revision FROM marking.equipment_settings WITH(UPDLOCK,HOLDLOCK) WHERE id=1",tx)) {
            object? existing=await read.ExecuteScalarAsync(ct);current=existing is null or DBNull?0:Convert.ToInt64(existing);
        }
        if(current!=expectedRevision)throw new EquipmentSettingsConflictException();
        long next=checked(current+1);
        using var save=Command(c,current==0?
            "INSERT marking.equipment_settings(id,line_number,devices_json,revision,updated_utc) OUTPUT inserted.revision,inserted.updated_utc VALUES(1,@line,@devices,@revision,SYSUTCDATETIME())":
            "UPDATE marking.equipment_settings SET line_number=@line,devices_json=@devices,revision=@revision,updated_utc=SYSUTCDATETIME() OUTPUT inserted.revision,inserted.updated_utc WHERE id=1",tx);
        save.Parameters.Add("@line",SqlDbType.Int).Value=values.LineNumber;
        save.Parameters.Add("@devices",SqlDbType.NVarChar,-1).Value=json;
        save.Parameters.Add("@revision",SqlDbType.BigInt).Value=next;
        DateTimeOffset modified;
        await using(var reader=await save.ExecuteReaderAsync(ct)) {
            if(!await reader.ReadAsync(ct))throw new IOException("Настройки оборудования не сохранены.");
            modified=new(DateTime.SpecifyKind(reader.GetDateTime(1),DateTimeKind.Utc));
        }
        await tx.CommitAsync(ct);
        return new(next,values,modified);
    }
}
