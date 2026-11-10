using System.Data;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository : IArticleBatchStore {
    public async Task<ArticleRecord?> ReadActiveArticleAsync(CancellationToken ct) {
        string? code=null;
        await using(var c=await OpenAsync(ct)) {
            using var q=Command(c,"SELECT TOP(2) ProductCode FROM dbo.LabelData WHERE JSON_VALUE(local_fields,'$.__packlabelling_active')=N'1'");
            await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct))code=r.GetString(0);
            if(await r.ReadAsync(ct))throw new InvalidDataException("В локальной базе несколько активных снимков партии. Требуется проверка настроек станции.");
        }
        var article=code is null?null:await ReadArticleAsync(code,ct);
        return article?.LocalFields.GetValueOrDefault(BatchCoordinator.ActiveKey)=="1"?article:null;
    }
    public async Task<ArticleRecord> SaveBatchConfirmationAsync(ArticleRecord expected,BatchConfirmation confirmation,CancellationToken ct) {
        if(confirmation.Version!=1||confirmation.StationId!=_stationId||confirmation.Product.Code!=expected.Code)throw new InvalidDataException("Подтверждение партии не относится к этому артикулу и станции.");
        string json=BatchCoordinator.Serialize(confirmation);
        if(json.Length>2048)throw new InvalidDataException("Подтверждение партии превышает допустимый размер метаданных артикула.");
        await using var c=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        using(var clear=Command(c,"UPDATE dbo.LabelData WITH(UPDLOCK,HOLDLOCK) SET local_fields=JSON_MODIFY(local_fields,'$.__packlabelling_active',NULL) WHERE JSON_VALUE(local_fields,'$.__packlabelling_active')=N'1' AND ProductCode<>@code",tx)) {
            clear.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=expected.Code;await clear.ExecuteNonQueryAsync(ct);
        }
        // cached_utc is the version of the base ERP row. Background refreshes preserve
        // local_fields; an intervening changed ERP row must force a fresh confirmation.
        using var q=Command(c,@"UPDATE dbo.LabelData SET local_fields=JSON_MODIFY(JSON_MODIFY(local_fields,'$.__packlabelling_batch',@confirmation),'$.__packlabelling_active',N'1')
WHERE ProductCode=@code AND cached_utc=@cached AND BatchNumber=@batch AND BatchDate=@date",tx);
        q.Parameters.Add("@confirmation",SqlDbType.NVarChar,-1).Value=json;
        q.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=expected.Code;
        q.Parameters.Add("@cached",SqlDbType.DateTime2).Value=expected.CachedUtc.UtcDateTime;
        q.Parameters.Add("@batch",SqlDbType.Int).Value=int.Parse(expected.Value("BatchNumber")!,System.Globalization.CultureInfo.InvariantCulture);
        q.Parameters.Add("@date",SqlDbType.Date).Value=DateOnly.ParseExact(expected.Value("BatchDate")!,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue);
        if(await q.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Данные артикула изменились во время подтверждения. Повторите поиск партии.");
        await tx.CommitAsync(ct);
        return expected with{LocalFields=expected.LocalFields.SetItem(BatchCoordinator.MetadataKey,json).SetItem(BatchCoordinator.ActiveKey,"1")};
    }
}
