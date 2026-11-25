using System.Text.Json;
using System.Data;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository {
    public async Task<PrintArtifact?> ReadArtifactAsync(Guid id,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT metadata,prn,png FROM marking.print_artifacts WHERE job_id=@id");
        q.Parameters.AddWithValue("id",id);
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        var info=JsonSerializer.Deserialize<LabelPreviewInfo>(r.GetString(0),WireJson.Options)??throw new InvalidDataException("Пустые параметры отпечатка.");
        var result=new PrintArtifact(info,(byte[])r[1],r.IsDBNull(2)?null:(byte[])r[2]);
        if(info.JobId!=id)throw new InvalidDataException("Неверный идентификатор сохранённого отпечатка.");
        result.Validate();return result;
    }
    public async Task SaveArtifactAsync(PrintArtifact artifact,CancellationToken ct) {
        artifact.Validate();
        await using(var c=await OpenAsync(ct)) {
            await using var q=Command(c,@"INSERT INTO marking.print_artifacts(job_id,metadata,prn,png)
SELECT @id,@metadata,@prn,@png WHERE NOT EXISTS(SELECT 1 FROM marking.print_artifacts WITH(UPDLOCK,HOLDLOCK) WHERE job_id=@id)");
            q.Parameters.AddWithValue("id",artifact.Info.JobId);
            q.Parameters.AddWithValue("metadata",JsonSerializer.Serialize(artifact.Info,WireJson.Options));
            q.Parameters.Add("prn",SqlDbType.VarBinary,-1).Value=artifact.Prn;
            q.Parameters.Add("png",SqlDbType.VarBinary,-1).Value=(object?)artifact.Png??DBNull.Value;
            await q.ExecuteNonQueryAsync(ct);
        }
        var stored=await ReadArtifactAsync(artifact.Info.JobId,ct);
        if(stored is null || !stored.SameAs(artifact))throw new InvalidDataException("Сохранённый отпечаток нельзя заменить; печать заблокирована.");
    }
}
