using System.Data;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository {
    private const string AppliedJob="stage=4";
    private const string AppliedRoll=AppliedJob+" AND marker=0 AND printed_utc IS NOT NULL";
    private const string StoredQr="COALESCE(NULLIF(LTRIM(RTRIM(qr_code)),N''),"+
        "NULLIF(LTRIM(RTRIM(JSON_VALUE(unit_json,N'$.labelFields.\"УникКод\"'))),N''))";
    private const string ExportablePrintedRoll=AppliedRoll+
        " AND LOWER(JSON_VALUE(unit_json,'$.kind')) IN ('roll','0')"+
        " AND LOWER(JSON_VALUE(unit_json,'$.labelFields.QREnabled')) IN ('1','true')"+
        " AND LEN("+StoredQr+")=27";
    private const string PrintedRollAcknowledged="sent=1";
    private const string ReplicationColumns="id,request_key,marker,unit_json,job_sequence,stage,created_utc,station_id,revision,"+
        "updated_utc,sent_utc,printed_utc,applied_utc,error,manual_applied,"+StoredQr;

    internal async Task<ReplicatedPrintJob[]> ReadExportablePrintedRollsAsync(int limit,Guid? after,bool acknowledged,CancellationToken ct) {
        await using var connection=await OpenAsync(ct);
        string filter=acknowledged?PrintedRollAcknowledged:"NOT "+PrintedRollAcknowledged;
        using var select=Command(connection,"SELECT TOP(@limit) "+ReplicationColumns+
            " FROM marking.print_jobs WHERE "+ExportablePrintedRoll+
            " AND "+filter+" AND (@after IS NULL OR id>@after) ORDER BY id");
        select.Parameters.Add("@limit",SqlDbType.Int).Value=limit;
        select.Parameters.Add("@after",SqlDbType.UniqueIdentifier).Value=(object?)after??DBNull.Value;
        return await ReadReplicationRowsAsync(select,ct);
    }

    public async Task<long> CountPendingPrintedRollsAsync(CancellationToken ct) {
        await using var connection=await OpenAsync(ct);
        using var select=Command(connection,"SELECT COUNT_BIG(*) FROM marking.print_jobs WHERE "+
            ExportablePrintedRoll+" AND NOT "+PrintedRollAcknowledged);
        return Convert.ToInt64(await select.ExecuteScalarAsync(ct));
    }

    public async Task<ReplicatedPrintJob[]> ReadPrintedRollBatchAsync(PrintedRollBatch batch,CancellationToken ct) {
        await using var connection=await OpenAsync(ct);
        using var select=Command(connection,"SELECT "+ReplicationColumns+" FROM marking.print_jobs WHERE "+AppliedRoll+@"
 AND COALESCE(NULLIF(LTRIM(RTRIM(JSON_VALUE(unit_json,'$.labelFields.ProductEKN'))),''),
    JSON_VALUE(unit_json,'$.product.code')) COLLATE Latin1_General_100_BIN2=@ekn
 AND TRY_CONVERT(int,JSON_VALUE(unit_json,'$.product.batch'))=@batch
 AND TRY_CONVERT(date,JSON_VALUE(unit_json,'$.product.batchDate'),23)=@date
 ORDER BY printed_utc,id");
        select.Parameters.Add("@ekn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=batch.Ekn;
        select.Parameters.Add("@batch",SqlDbType.Int).Value=batch.Number;
        select.Parameters.Add("@date",SqlDbType.Date).Value=batch.Date.ToDateTime(TimeOnly.MinValue);
        return await ReadReplicationRowsAsync(select,ct);
    }
}
