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
    public async Task<ArticleRecord> SaveBatchConfirmationAsync(ArticleRecord expected,BatchConfirmation confirmation,CancellationToken ct,bool replaceSource=false) {
        if(confirmation.Version!=1||confirmation.StationId!=_stationId||confirmation.Product.Code!=expected.Code)throw new InvalidDataException("Подтверждение партии не относится к этому артикулу и станции.");
        string json=BatchCoordinator.Serialize(confirmation);
        if(json.Length>2048)throw new InvalidDataException("Подтверждение партии превышает допустимый размер метаданных артикула.");
        await using var c=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        System.Collections.Immutable.ImmutableSortedDictionary<string,string> localFields;
        using(var metadata=Command(c,"SELECT local_fields FROM dbo.LabelData WITH(UPDLOCK,HOLDLOCK) WHERE ProductCode=@code",tx)) {
            metadata.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=expected.Code;
            string? existing=await metadata.ExecuteScalarAsync(ct) as string;
            localFields=existing is null?System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal):LabelFieldsConverter.Parse(existing)??System.Collections.Immutable.ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal);
        }
        if(!localFields.Where(p=>!p.Key.StartsWith("__packlabelling_",StringComparison.Ordinal)).SequenceEqual(expected.LocalFields.Where(p=>!p.Key.StartsWith("__packlabelling_",StringComparison.Ordinal))))
            throw new InvalidOperationException("Локальные поля артикула изменились. Повторите поиск и подтверждение партии.");
        if(localFields.Keys.Append(BatchCoordinator.MetadataKey).Append(BatchCoordinator.ActiveKey).Distinct(StringComparer.Ordinal).Count()>64)
            throw new InvalidOperationException("В артикуле слишком много локальных полей для сохранения подтверждённой партии.");
        // Full ERP row and confirmation become visible together, preserving the old
        // active snapshot on cancellation, a stale source or a failed confirmation.
        if(replaceSource&&await StoreArticleInTransactionAsync(c,tx,expected,ct)!=1)
            throw new InvalidOperationException("Строка ERP устарела или код занят ручным артикулом. Повторите выбор партии.");
        // Durable uniqueness across all shifts, using the existing request journal.
        // No print job is fabricated and no extra schema/DDL permission is required.
        string identity=LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(new{Station=_stationId,confirmation.Product.Code,confirmation.Product.Batch,confirmation.Product.BatchDate},WireJson.Options));
        string prefix="batch-confirmation/"+identity+"/";
        string proof=prefix+LabelIdentity.Hash(System.Text.Encoding.UTF8.GetBytes(confirmation.ShiftKey));
        using(var previous=Command(c,"SELECT TOP(1) request_key FROM marking.requests WITH(UPDLOCK,HOLDLOCK) WHERE request_key LIKE @prefix+N'%' AND request_key<>@proof",tx)) {
            previous.Parameters.Add("@prefix",SqlDbType.NVarChar,200).Value=prefix;previous.Parameters.Add("@proof",SqlDbType.NVarChar,200).Value=proof;
            if(await previous.ExecuteScalarAsync(ct) is not null)throw new InvalidOperationException("Эта партия уже подтверждалась для другой смены. Создайте новую партию в 1С или задайте новую автономную партию.");
        }
        using(var remember=Command(c,"IF NOT EXISTS(SELECT 1 FROM marking.requests WITH(UPDLOCK,HOLDLOCK) WHERE request_key=@proof) INSERT marking.requests(request_key,stage,updated_utc) VALUES(@proof,2,SYSUTCDATETIME())",tx)) {
            remember.Parameters.Add("@proof",SqlDbType.NVarChar,200).Value=proof;await remember.ExecuteNonQueryAsync(ct);
        }
        using(var clear=Command(c,"UPDATE dbo.LabelData WITH(UPDLOCK,HOLDLOCK) SET local_fields=JSON_MODIFY(local_fields,'$.__packlabelling_active',NULL) WHERE JSON_VALUE(local_fields,'$.__packlabelling_active')=N'1' AND ProductCode<>@code",tx)) {
            clear.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=expected.Code;await clear.ExecuteNonQueryAsync(ct);
        }
        // cached_utc is the version of the base ERP row. Background refreshes preserve
        // local_fields; an intervening changed ERP row must force a fresh confirmation.
        using var q=Command(c,@"UPDATE dbo.LabelData SET BatchNumber=@newBatch,BatchDate=@newDate,local_fields=JSON_MODIFY(JSON_MODIFY(local_fields,'$.__packlabelling_batch',@confirmation),'$.__packlabelling_active',N'1')
WHERE ProductCode=@code AND cached_utc=@cached AND BatchNumber=@batch AND BatchDate=@date",tx);
        q.Parameters.Add("@confirmation",SqlDbType.NVarChar,-1).Value=json;
        q.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=expected.Code;
        q.Parameters.Add("@cached",SqlDbType.DateTime2).Value=expected.CachedUtc.UtcDateTime;
        q.Parameters.Add("@batch",SqlDbType.Int).Value=int.Parse(expected.Value("BatchNumber")!,System.Globalization.CultureInfo.InvariantCulture);
        q.Parameters.Add("@date",SqlDbType.Date).Value=DateOnly.ParseExact(expected.Value("BatchDate")!,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue);
        q.Parameters.Add("@newBatch",SqlDbType.Int).Value=int.Parse(confirmation.Product.Batch,System.Globalization.CultureInfo.InvariantCulture);
        q.Parameters.Add("@newDate",SqlDbType.Date).Value=confirmation.Product.BatchDate.ToDateTime(TimeOnly.MinValue);
        if(await q.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Данные артикула изменились во время подтверждения. Повторите поиск партии.");
        await tx.CommitAsync(ct);
        return BatchCoordinator.WithBatch(expected,confirmation.Product.Batch,confirmation.Product.BatchDate) with{LocalFields=localFields.SetItem(BatchCoordinator.MetadataKey,json).SetItem(BatchCoordinator.ActiveKey,"1")};
    }
}
