using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository {
    public async Task<UnitData?> ReadFrozenPalletAsync(string number,string productCode,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT TOP(1) unit_json FROM marking.print_jobs WHERE marker=1 AND stage=4 AND JSON_VALUE(unit_json,'$.number')=@number AND JSON_VALUE(unit_json,'$.product.code')=@product ORDER BY job_sequence DESC");
        q.Parameters.AddWithValue("number",number);q.Parameters.AddWithValue("product",productCode);
        return await q.ExecuteScalarAsync(ct) is string json?JsonSerializer.Deserialize<UnitData>(json,WireJson.Options):null;
    }
    public async Task<PrintJob> CreateApplicationRetryAsync(Guid failedJobId,CancellationToken ct,string? lineRequestKey=null) {
        await using var c=await OpenAsync(ct);await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        Guid root;int attempt;MarkerId marker;string frozen,originalKey,originalUnitJson;
        await using(var q=Command(c,@"SELECT COALESCE(p.retry_root,p.id),p.application_attempt,p.marker,p.unit_json,
COALESCE(r.request_key,p.request_key),COALESCE(r.unit_json,p.unit_json)
FROM marking.print_jobs p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN marking.print_jobs r ON r.id=p.retry_root
WHERE p.id=@id AND p.stage=6 AND p.applied_utc IS NULL",tx)) {
            q.Parameters.AddWithValue("id",failedJobId);await using var r=await q.ExecuteReaderAsync(ct);
            if(!await r.ReadAsync(ct))throw new InvalidOperationException("Задание уже обработано или не ожидает повтора.");
            root=r.GetGuid(0);attempt=checked(r.GetInt32(1)+1);marker=(MarkerId)r.GetInt32(2);frozen=r.GetString(3);originalKey=r.GetString(4);originalUnitJson=r.GetString(5);
        }
        await using(var q=Command(c,"SELECT COUNT(*) FROM marking.print_jobs WITH(UPDLOCK,HOLDLOCK) WHERE (retry_root=@root OR id=@root) AND (stage=4 OR application_attempt>=@attempt)",tx)) {
            q.Parameters.AddWithValue("root",root);q.Parameters.AddWithValue("attempt",attempt);
            if(Convert.ToInt32(await q.ExecuteScalarAsync(ct))!=0)throw new InvalidOperationException("Повтор уже создан или изделие промаркировано.");
        }
        Guid id=Guid.NewGuid();string key="retry/"+root.ToString("N")+"/"+attempt;
        var unit=JsonSerializer.Deserialize<UnitData>(frozen,WireJson.Options)??throw new InvalidDataException("Повреждены данные этикетки.");
        if(lineRequestKey is not null) {
            await using var claim=Command(c,@"UPDATE marking.requests SET stage=1,updated_utc=SYSUTCDATETIME()
WHERE request_key=@key AND stage=0 AND unit_identity=@unit",tx);
            claim.Parameters.AddWithValue("key",lineRequestKey);
            claim.Parameters.AddWithValue("unit",unit.Number);
            if(await claim.ExecuteNonQueryAsync(ct)!=1)
                throw new InvalidOperationException("Новый запрос намотчика уже обработан или относится к другому рулону.");
            unit=ManualArticles.WithLineRequest(unit,lineRequestKey);
            frozen=JsonSerializer.Serialize(unit,WireJson.Options);
        }
        await using(var reserve=Command(c,"EXEC marking.reserve_print_qr @id,@station,@key,@unit",tx)) {
            reserve.Parameters.AddWithValue("id",id);
            reserve.Parameters.AddWithValue("station",_stationId);
            reserve.Parameters.AddWithValue("key",key);
            reserve.Parameters.AddWithValue("unit",frozen);
            await SqlPrintQr.ExecuteAsync(reserve,unit.Number,ct);
        }
        await using var insert=Command(c,@"DECLARE @seq bigint=NEXT VALUE FOR marking.job_sequence;
INSERT marking.print_jobs(id,station_id,request_key,marker,unit_json,job_sequence,stage,created_utc,updated_utc,retry_root,application_attempt)
VALUES(@id,@station,@key,@marker,@unit,@seq,0,SYSUTCDATETIME(),SYSUTCDATETIME(),@root,@attempt);
SELECT @seq;",tx);
        insert.Parameters.AddWithValue("id",id);insert.Parameters.AddWithValue("station",_stationId);insert.Parameters.AddWithValue("key",key);
        insert.Parameters.AddWithValue("marker",(int)marker);insert.Parameters.AddWithValue("unit",frozen);insert.Parameters.AddWithValue("root",root);insert.Parameters.AddWithValue("attempt",attempt);
        var original=JsonSerializer.Deserialize<UnitData>(originalUnitJson,WireJson.Options)
            ??throw new InvalidDataException("Повреждены исходные данные этикетки.");
        uint seq=checked((uint)Convert.ToInt64(await insert.ExecuteScalarAsync(ct)));await tx.CommitAsync(ct);
        return new(id,key,marker,unit,seq,JobStage.Queued,DateTimeOffset.UtcNow,root,attempt,originalKey){RetrySourceUnit=original};
    }
}
