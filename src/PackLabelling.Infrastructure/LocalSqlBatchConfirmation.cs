using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed partial class LocalSqlRepository : IArticleBatchStore, ILocalBatchCatalog {
    private const string BatchIdentity = "(product_ekn=@ekn OR (@ekn IS NULL AND product_ekn IS NULL AND product_code=@code))";

    public async Task<ArticleRecord?> ReadActiveArticleAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        return await ReadArticleRowAsync(c,null,"JOIN marking.batches b ON ("+ArticleBatchLink+")","b.is_active=1",null,false,false,ct);
    }
    public async Task<BatchTablePage> ListBatchesAsync(int offset,int pageSize,CancellationToken ct,long? focusId=null) {
        if(offset<0||pageSize is <1 or >200)throw new ArgumentOutOfRangeException(nameof(pageSize));
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using var totalQuery=Command(c,"SELECT COUNT_BIG(*) FROM marking.batches",tx);
        long total=Convert.ToInt64(await totalQuery.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture);
        if(focusId is >0) {
            await using var focus=Command(c,@"SELECT COUNT_BIG(*) FROM marking.batches b
JOIN marking.batches selected ON selected.id=@id
WHERE b.recorded_utc>selected.recorded_utc OR (b.recorded_utc=selected.recorded_utc AND b.id>selected.id)",tx);
            focus.Parameters.Add("@id",SqlDbType.BigInt).Value=focusId.Value;
            long rowsBefore=Convert.ToInt64(await focus.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture);
            offset=checked((int)(rowsBefore/pageSize*pageSize));
        }
        await using var query=Command(c,@"SELECT product_ekn,product_code,batch_number,batch_date,is_active,id FROM marking.batches
ORDER BY recorded_utc DESC,id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",tx);
        query.Parameters.Add("@offset",SqlDbType.Int).Value=offset;
        query.Parameters.Add("@size",SqlDbType.Int).Value=pageSize;
        var rows=new List<BatchTableRow>();
        await using(var r=await query.ExecuteReaderAsync(ct)) {
            while(await r.ReadAsync(ct))rows.Add(new(r.IsDBNull(0)?null:r.GetString(0),r.GetString(1),
                r.IsDBNull(2)?null:r.GetInt32(2),r.IsDBNull(3)?null:DateOnly.FromDateTime(r.GetDateTime(3)),r.GetBoolean(4),r.GetInt64(5)));
        }
        await tx.CommitAsync(ct);
        return new(total,offset,rows.ToArray());
    }
    public async Task<BatchRegistration> AddBatchAsync(string ekn,int number,DateOnly date,ArticleRecord? articleToImport,CancellationToken ct) {
        if(articleToImport is null||articleToImport.Ekn!=ekn||articleToImport.Batch()!=(number,date)||number<1)
            throw new InvalidOperationException("Партия должна совпадать с данными 1С.");
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        var article=await ReadArticleInTransactionAsync(c,tx,ekn,ct,locked:true);
        if(article is null) {
            if(articleToImport?.Ekn!=ekn)throw new KeyNotFoundException("Артикул с EKN "+ekn+" не найден.");
            article=articleToImport;
            await StoreArticleInTransactionAsync(c,tx,article,null,ct);
        }
        var registration=await StoreBatchAsync(c,tx,article,number,date,null,ct);
        await tx.CommitAsync(ct);
        return registration;
    }
    public async Task<bool> DeleteEmptyBatchAsync(long id,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        using var delete=Command(c,"EXEC marking.delete_empty_batch @id",tx);
        delete.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        object? result;
        try {result=await delete.ExecuteScalarAsync(ct);}
        catch(SqlException ex) when(ex.Number==2812) {throw new InvalidOperationException("Обновите схему локальной базы.",ex);}
        if(result is not bool wasActive)
            throw new InvalidOperationException("В партии есть изделия, ожидается подтверждение или партия уже удалена.");
        await tx.CommitAsync(ct);
        return wasActive;
    }
    public async Task<ArticleRecord> SaveBatchConfirmationAsync(ArticleRecord expected,BatchConfirmation confirmation,CancellationToken ct,bool replaceSource=false,bool existingBatchOnly=false) {
        if(confirmation.Version!=1||confirmation.StationId!=_stationId||confirmation.Product.Code!=expected.Code||
            (confirmation.ProductEkn is not null&&confirmation.ProductEkn!=expected.Ekn))
            throw new InvalidDataException("Подтверждение партии не относится к этому артикулу и станции.");
        var confirmed=BatchCoordinator.WithBatch(expected,confirmation.Product.Batch,confirmation.Product.BatchDate);
        int number=confirmed.Batch()!.Value.Number;
        var date=confirmation.Product.BatchDate;
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        var existing=await FindArticleForRefreshAsync(c,tx,expected,ct);
        var current=existing is null?null:await ReadArticleInTransactionAsync(c,tx,existing,ct,locked:true);
        var local=ArticleLocalFields(current?.LocalFields??expected.LocalFields.Clear());
        if(!local.SequenceEqual(ArticleLocalFields(expected.LocalFields)))
            throw new InvalidOperationException("Локальные поля артикула изменились. Повторите поиск и подтверждение партии.");
        if(replaceSource) {
            if(await StoreArticleInTransactionAsync(c,tx,expected,existing,ct,explicitErpRefresh:true)!=1)
                throw new InvalidOperationException("Строка 1С устарела. Повторите выбор партии.");
            local=local.Remove(ArticleFields.ManualOriginKey);
        } else if(current is null||current.Code!=expected.Code||current.CachedUtc!=expected.CachedUtc||
            BatchCoordinator.Fingerprint(current)!=BatchCoordinator.Fingerprint(expected)) {
            throw new InvalidOperationException("Данные артикула или партии изменились. Повторите поиск партии.");
        }
        await RequireUnusedBatchAsync(c,tx,expected,number,date,confirmation,ct,existingBatchOnly);
        using(var clear=Command(c,"UPDATE marking.batches WITH(UPDLOCK,HOLDLOCK) SET is_active=0 WHERE is_active=1",tx))
            await clear.ExecuteNonQueryAsync(ct);
        string json=BatchCoordinator.Serialize(confirmation with{ProductEkn=expected.Ekn});
        await StoreBatchAsync(c,tx,expected,number,date,json,ct);
        await tx.CommitAsync(ct);
        return confirmed with{LocalFields=local.SetItem(BatchCoordinator.MetadataKey,json).SetItem(BatchCoordinator.ActiveKey,"1")};
    }

    private async Task RequireUnusedBatchAsync(SqlConnection c,SqlTransaction tx,ArticleRecord article,int number,DateOnly date,BatchConfirmation confirmation,CancellationToken ct,bool existingBatchOnly) {
        const string reused="Эта партия уже подтверждалась для другой смены. Задайте новую партию.";
        using(var previous=Command(c,@"SELECT COALESCE(JSON_VALUE(confirmation,'$.shiftKey'),N'') FROM marking.batches WITH(UPDLOCK,HOLDLOCK)
WHERE "+BatchIdentity+" AND batch_number=@number AND batch_date=@date",tx)) {
            AddBatchIdentity(previous,article);
            AddBatchNumberAndDate(previous,number,date);
            var shift=(string?)await previous.ExecuteScalarAsync(ct);
            if(shift is null&&existingBatchOnly)throw new InvalidOperationException("Выбранная партия отсутствует в локальной базе.");
            if(!string.IsNullOrEmpty(shift)&&shift!=confirmation.ShiftKey)throw new InvalidOperationException(reused);
        }
        // Keep validating proofs recorded before the separate batch table existed.
        string identity=LabelIdentity.Hash(JsonSerializer.SerializeToUtf8Bytes(new{Station=_stationId,confirmation.Product.Code,confirmation.Product.Batch,confirmation.Product.BatchDate},WireJson.Options));
        string prefix="batch-confirmation/"+identity+"/";
        string proof=prefix+LabelIdentity.Hash(Encoding.UTF8.GetBytes(confirmation.ShiftKey));
        using var legacy=Command(c,"SELECT TOP(1) request_key FROM marking.requests WHERE request_key LIKE @prefix+N'%' AND request_key<>@proof",tx);
        legacy.Parameters.Add("@prefix",SqlDbType.NVarChar,200).Value=prefix;
        legacy.Parameters.Add("@proof",SqlDbType.NVarChar,200).Value=proof;
        if(await legacy.ExecuteScalarAsync(ct) is not null)throw new InvalidOperationException(reused);
    }
    private static async Task<BatchRegistration> StoreBatchAsync(SqlConnection c,SqlTransaction tx,ArticleRecord article,int number,DateOnly date,string? confirmation,CancellationToken ct) {
        string key=BatchIdentity+" AND batch_number=@number AND batch_date=@date";
        using var q=Command(c,@"DECLARE @id bigint=(SELECT id FROM marking.batches WITH(UPDLOCK,HOLDLOCK) WHERE "+key+@");
IF @id IS NULL
BEGIN
 INSERT marking.batches(product_ekn,product_code,batch_number,batch_date,recorded_utc,confirmation,is_active)
 VALUES(@ekn,@code,@number,@date,SYSUTCDATETIME(),@confirmation,CASE WHEN @confirmation IS NULL THEN 0 ELSE 1 END);
 SELECT CONVERT(bigint,SCOPE_IDENTITY()),CONVERT(bit,1);
END
ELSE
BEGIN
 IF @confirmation IS NOT NULL
  UPDATE marking.batches SET recorded_utc=SYSUTCDATETIME(),product_code=@code,confirmation=@confirmation,is_active=1
  WHERE id=@id;
 SELECT @id,CONVERT(bit,0);
END;",tx);
        AddBatchIdentity(q,article);
        AddBatchNumberAndDate(q,number,date);
        q.Parameters.Add("@confirmation",SqlDbType.NVarChar,-1).Value=(object?)confirmation??DBNull.Value;
        await using var result=await q.ExecuteReaderAsync(ct);
        if(!await result.ReadAsync(ct))throw new InvalidDataException("Партия не сохранена.");
        return new(result.GetInt64(0),result.GetBoolean(1));
    }
    private static void AddBatchIdentity(SqlCommand command,ArticleRecord article) {
        command.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=article.Code;
        command.Parameters.Add("@ekn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=(object?)article.Ekn??DBNull.Value;
    }
    private static void AddBatchNumberAndDate(SqlCommand command,int number,DateOnly date) {
        command.Parameters.Add("@number",SqlDbType.Int).Value=number;
        command.Parameters.Add("@date",SqlDbType.Date).Value=date.ToDateTime(TimeOnly.MinValue);
    }
}
