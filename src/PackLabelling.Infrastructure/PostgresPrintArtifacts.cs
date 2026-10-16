using System.Text.Json;
using NpgsqlTypes;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class PostgresRepository {
    public async Task<PrintArtifact?> ReadArtifactAsync(Guid id,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT metadata::text,prn,png FROM marking.print_artifacts WHERE job_id=@id");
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
VALUES(@id,CAST(@metadata AS jsonb),@prn,@png) ON CONFLICT(job_id) DO NOTHING");
            q.Parameters.AddWithValue("id",artifact.Info.JobId);
            q.Parameters.AddWithValue("metadata",JsonSerializer.Serialize(artifact.Info,WireJson.Options));
            q.Parameters.AddWithValue("prn",NpgsqlDbType.Bytea,artifact.Prn);
            q.Parameters.AddWithValue("png",NpgsqlDbType.Bytea,(object?)artifact.Png??DBNull.Value);
            await q.ExecuteNonQueryAsync(ct);
        }
        var stored=await ReadArtifactAsync(artifact.Info.JobId,ct);
        if(stored is null || !stored.SameAs(artifact))throw new InvalidDataException("Сохранённый отпечаток нельзя заменить; печать заблокирована.");
    }
}
