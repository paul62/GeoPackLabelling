using System.Collections.Immutable;
using System.Globalization;
using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed partial class LocalSqlRepository : IArticleStore, ILocalArticleCatalog, IManualArticleCatalog,IEditableArticleCatalog {
    public async Task<ArticleEditView> ReadArticleForEditAsync(string key,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        return ManualArticles.ForEdit(await ReadCatalogArticleAsync(c,null,key,ct)??throw new InvalidOperationException("Артикул удалён или не найден. Обновите список."));
    }
    public async Task UpdateLocalArticleAsync(string key,string expectedVersion,ManualArticleDraft draft,CancellationToken ct) {
        var updated=ManualArticles.Validate(draft);
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        var current=await RequireCurrentArticleAsync(c,tx,key,expectedVersion,ct);
        if(current.Ekn!=updated.Ekn&&await FindArticleForRefreshAsync(c,tx,updated,ct) is not null)
            throw new InvalidOperationException("Артикул с таким EKN уже существует.");
        updated=updated with{Fields=updated.Fields.SetItem("ProductCode",current.LegacyCode)
            .SetItem("LabelTemplate",current.Value("LabelTemplate")).SetItem("PalletLabelTemplate",current.Value("PalletLabelTemplate"))};
        bool fieldsChanged=!current.Fields.SequenceEqual(updated.Fields);
        var previousLocal=ArticleLocalFields(current.LocalFields);
        var local=ManualArticles.WithTemplates(previousLocal,draft.Templates);
        if(!fieldsChanged&&previousLocal.SequenceEqual(local)){await tx.CommitAsync(ct);return;}
        string filter=ParseCatalogKey(key).Ekn is not null?"ProductEKN=@existingEkn":"ProductEKN IS NULL AND ProductCode=@legacyCode";
        await using var save=Command(c,"UPDATE dbo.LabelData SET "+ArticleUpdates+",cached_utc=@cached,local_fields=@local WHERE "+filter,tx);
        AddArticleParameters(save,updated);
        AddCatalogIdentity(save,key);
        save.Parameters.Add("@local",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(local,WireJson.Options);
        if(await save.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Артикул не сохранён. Обновите список.");
        if(current.Ekn!=updated.Ekn)await MoveArticleBatchesAsync(c,tx,current,updated.Ekn!,ct);
        else if(fieldsChanged)await ClearActiveBatchAsync(c,tx,current,ct);
        await tx.CommitAsync(ct);
    }
    public async Task DeleteLocalArticleAsync(string key,string expectedVersion,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        var current=await RequireCurrentArticleAsync(c,tx,key,expectedVersion,ct);
        await ClearActiveBatchAsync(c,tx,current,ct);
        using var delete=Command(c,"EXEC marking.delete_article @existingEkn,@legacyCode",tx);
        AddCatalogIdentity(delete,key);
        if(await delete.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Артикул уже удалён. Обновите список.");
        await tx.CommitAsync(ct);
    }
    private static async Task LockArticleCatalogAsync(SqlConnection c,SqlTransaction tx,CancellationToken ct) {
        using var command=Command(c,@"DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource=N'PackLabelling.ArticleCatalog', @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=2000;
SELECT @result;",tx);
        if(Convert.ToInt32(await command.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture)<0)
            throw new InvalidOperationException("Каталог занят. Повторите операцию.");
    }
    private static (string? Ekn,string? Legacy) ParseCatalogKey(string key) {
        if(key.StartsWith(ManualArticles.LegacyKeyPrefix,StringComparison.Ordinal)) {
            string legacy=key[ManualArticles.LegacyKeyPrefix.Length..];
            if(legacy.Length is <1 or >8)throw new ArgumentException("Некорректный ключ старого артикула.");
            return (null,legacy);
        }
        ArticleProductionRepository.RequireStoredEkn(key);
        return (key,null);
    }
    private static void AddCatalogIdentity(SqlCommand command,string key) {
        var (ekn,legacy)=ParseCatalogKey(key);
        command.Parameters.Add("@existingEkn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=(object?)ekn??DBNull.Value;
        command.Parameters.Add("@legacyCode",SqlDbType.NVarChar,8).Value=(object?)legacy??DBNull.Value;
    }
    private static Task<ArticleRecord?> ReadCatalogArticleAsync(SqlConnection c,SqlTransaction? tx,string key,CancellationToken ct,bool locked=false) {
        var (ekn,legacy)=ParseCatalogKey(key);
        string filter=ekn is not null?"a.ProductEKN=@key":"a.ProductEKN IS NULL AND a.ProductCode=@key";
        return ReadArticleRowAsync(c,tx,null,filter,ekn??legacy,ekn is not null,locked,ct);
    }
    private static async Task<ArticleRecord> RequireCurrentArticleAsync(SqlConnection c,SqlTransaction tx,string key,string expectedVersion,CancellationToken ct) {
        var current=await ReadCatalogArticleAsync(c,tx,key,ct,locked:true)??throw new InvalidOperationException("Артикул удалён. Обновите список.");
        if(ManualArticles.Version(current)!=expectedVersion)throw new InvalidOperationException("Артикул изменился после открытия. Обновите список и повторите правку.");
        return current;
    }
    private static async Task ClearActiveBatchAsync(SqlConnection c,SqlTransaction tx,ArticleRecord current,CancellationToken ct) {
        using var clear=Command(c,"UPDATE marking.batches SET is_active=0 WHERE is_active=1 AND "+BatchIdentity,tx);
        AddBatchIdentity(clear,current);
        await clear.ExecuteNonQueryAsync(ct);
    }
    private static async Task MoveArticleBatchesAsync(SqlConnection c,SqlTransaction tx,ArticleRecord current,string ekn,CancellationToken ct) {
        using var move=Command(c,@"IF EXISTS(SELECT 1 FROM marking.batches b WITH(UPDLOCK,HOLDLOCK)
WHERE b.product_ekn=@nextEkn AND EXISTS(SELECT 1 FROM marking.batches a WITH(UPDLOCK,HOLDLOCK)
 WHERE (a.product_ekn=@ekn OR (@ekn IS NULL AND a.product_ekn IS NULL AND a.product_code=@code))
 AND (a.batch_number=b.batch_number OR (a.batch_number IS NULL AND b.batch_number IS NULL))
 AND (a.batch_date=b.batch_date OR (a.batch_date IS NULL AND b.batch_date IS NULL))))
 THROW 51010,N'На новом EKN уже сохранена партия с тем же номером и датой.',1;
UPDATE marking.batches SET product_ekn=@nextEkn,is_active=0,
 confirmation=JSON_MODIFY(confirmation,'$.productEkn',@nextEkn) WHERE "+BatchIdentity,tx);
        AddBatchIdentity(move,current);
        move.Parameters.Add("@nextEkn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=ekn;
        await move.ExecuteNonQueryAsync(ct);
    }
    public async Task CreateManualArticleAsync(ManualArticleDraft draft,CancellationToken ct) {
        var article=ManualArticles.Validate(draft);
        await using var connection=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(connection,tx,ct);
        if(await FindArticleForRefreshAsync(connection,tx,article,ct) is not null)
            throw new InvalidOperationException("Артикул с таким EKN уже существует.");
        await using var save=Command(connection,"INSERT dbo.LabelData("+ErpArticleColumns.LocalList+",cached_utc,local_fields) VALUES("+ArticleValues+",@cached,@local)",tx);
        AddArticleParameters(save,article);
        save.Parameters.Add("@local",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(article.LocalFields,WireJson.Options);
        await save.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
    public async Task<ArticleTablePage> ListArticlesAsync(int offset,int pageSize,CancellationToken ct) {
        if(offset<0 || pageSize is <1 or >200)throw new ArgumentOutOfRangeException(nameof(pageSize));
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using var totalQuery=Command(c,"SELECT COUNT_BIG(*) FROM dbo.LabelData",tx);
        long total=Convert.ToInt64(await totalQuery.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture);
        await using var query=Command(c,"SELECT * FROM dbo.LabelData ORDER BY [ProductEKN],[ProductCode] OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",tx);
        query.Parameters.Add("@offset",SqlDbType.Int).Value=offset;
        query.Parameters.Add("@size",SqlDbType.Int).Value=pageSize;
        await using var r=await query.ExecuteReaderAsync(ct);
        string[] columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
        var rows=new List<string?[]>();int payloadBytes=0;
        const int payloadLimit=PipeWire.MaximumFrame/2; // Reserve the other half for status and the envelope.
        while(await r.ReadAsync(ct)) {
            var values=new string?[r.FieldCount];
            for(int i=0;i<values.Length;i++)values[i]=r.IsDBNull(i)?null:r.GetValue(i) switch {
                DateTime date=>date.ToString("yyyy-MM-dd HH:mm:ss.fffffff",CultureInfo.InvariantCulture),
                byte[] binary=>Convert.ToHexString(binary),
                object value=>Convert.ToString(value,CultureInfo.InvariantCulture)
            };
            int rowBytes=JsonSerializer.SerializeToUtf8Bytes(values,WireJson.Options).Length+1;
            if(rowBytes>payloadLimit)throw new InvalidDataException("Одна строка артикулов превышает допустимый размер IPC; значение не было усечено.");
            if(rows.Count>0&&payloadBytes+rowBytes>payloadLimit)break;
            payloadBytes+=rowBytes;rows.Add(values);
        }
        await r.DisposeAsync();await tx.CommitAsync(ct);
        return new(total,offset,columns,rows.ToArray());
    }

    public Task<ArticleRecord?> ReadArticleAsync(string ekn,CancellationToken ct)=>ReadArticleByEknAsync(ekn,ct);
    public async Task<ArticleRecord?> ReadArticleByEknAsync(string ekn,CancellationToken ct) {
        ArticleProductionRepository.RequireStoredEkn(ekn);
        await using var c=await OpenAsync(ct);
        return await ReadArticleInTransactionAsync(c,null,ekn,ct);
    }
    private const string ArticleBatchLink = "b.product_ekn=a.ProductEKN OR (a.ProductEKN IS NULL AND b.product_ekn IS NULL AND b.product_code=a.ProductCode)";
    private static readonly string ArticleProjection=string.Join(",",ErpArticleColumns.Local.Select(c=>"a.["+c.Name+"]"));
    private static async Task<ArticleRecord?> ReadArticleInTransactionAsync(SqlConnection c,SqlTransaction? tx,string key,CancellationToken ct,bool locked=false,bool byEkn=true) {
        string filter=byEkn?"a.ProductEKN=@key":"a.ProductEKN IS NULL AND a.ProductCode=@key";
        string lookup="OUTER APPLY (SELECT TOP(1) b.* FROM marking.batches b WHERE "+ArticleBatchLink+" ORDER BY b.recorded_utc DESC,b.id DESC) b";
        return await ReadArticleRowAsync(c,tx,lookup,filter,key,byEkn,locked,ct);
    }
    private static async Task<ArticleRecord?> ReadArticleRowAsync(SqlConnection c,SqlTransaction? tx,string? lookup,string filter,string? key,bool byEkn,bool locked,CancellationToken ct) {
        string batchColumns=lookup is null?"":",b.batch_number,b.batch_date,b.confirmation,b.is_active";
        await using var q=Command(c,"SELECT TOP(2) "+ArticleProjection+",a.cached_utc,a.local_fields"+batchColumns+" FROM dbo.LabelData a "+
            (locked?"WITH(UPDLOCK,HOLDLOCK) ":"")+lookup+" WHERE "+filter,tx);
        if(key is not null)q.Parameters.Add("@key",SqlDbType.NVarChar,byEkn?ArticleFields.EknMaxLength:8).Value=key;
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        var fields=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
        for(int i=0;i<ErpArticleColumns.Local.Length;i++) {
            var column=ErpArticleColumns.Local[i];
            fields[column.Name]=r.IsDBNull(i)?null:column.Type=="int"?r.GetInt32(i).ToString(CultureInfo.InvariantCulture):r.GetString(i);
        }
        int count=ErpArticleColumns.Local.Length;
        var local=ArticleLocalFields(LabelFieldsConverter.Parse(r.GetString(count+1))??ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal));
        if(lookup is not null) {
            fields["BatchNumber"]=r.IsDBNull(count+2)?null:r.GetInt32(count+2).ToString(CultureInfo.InvariantCulture);
            fields["BatchDate"]=r.IsDBNull(count+3)?null:r.GetDateTime(count+3).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(!r.IsDBNull(count+4))local=local.SetItem(BatchCoordinator.MetadataKey,r.GetString(count+4));
            if(!r.IsDBNull(count+5)&&r.GetBoolean(count+5))local=local.SetItem(BatchCoordinator.ActiveKey,"1");
        }
        var article=new ArticleRecord(fields.ToImmutable(),local,Utc(r.GetDateTime(count)));
        if(await r.ReadAsync(ct))throw new InvalidDataException("В локальной базе несколько артикулов с одним EKN. Уточните EKN в каталоге.");
        return article;
    }
    private static ImmutableSortedDictionary<string,string> ArticleLocalFields(ImmutableSortedDictionary<string,string> fields)=>
        fields.Remove(BatchCoordinator.MetadataKey).Remove(BatchCoordinator.ActiveKey);
    public async Task StoreArticleAsync(ArticleRecord article,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockArticleCatalogAsync(c,tx,ct);
        var existing=await FindArticleForRefreshAsync(c,tx,article,ct);
        if(await StoreArticleInTransactionAsync(c,tx,article,existing,ct)==1&&article.Batch() is {} batch)
            await StoreBatchAsync(c,tx,article,batch.Number,batch.Date,null,ct);
        await tx.CommitAsync(ct);
    }
    private static readonly string ArticleValues=string.Join(",",ErpArticleColumns.Local.Select((_,i)=>"@p"+i));
    private static readonly string ArticleUpdates=string.Join(",",ErpArticleColumns.Local.Select((col,i)=>"["+col.Name+"]=@p"+i));
    private static void AddArticleParameters(SqlCommand save,ArticleRecord article) {
        for(int i=0;i<ErpArticleColumns.Local.Length;i++) {
            var column=ErpArticleColumns.Local[i];
            var value=column.Name=="ProductEKN"?article.Ekn:article.Value(column.Name);
            var parameter=save.Parameters.Add("@p"+i,column.Type=="int"?SqlDbType.Int:SqlDbType.NVarChar);
            if(column.Length>0)parameter.Size=column.Length;
            parameter.Value=value is null?DBNull.Value:column.Type=="int"?int.Parse(value,CultureInfo.InvariantCulture):value;
        }
        save.Parameters.Add("@cached",SqlDbType.DateTime2).Value=article.CachedUtc.UtcDateTime;
    }
    private static async Task<string?> FindArticleForRefreshAsync(SqlConnection c,SqlTransaction tx,ArticleRecord article,CancellationToken ct) {
        string ekn=article.Ekn??throw new InvalidDataException("Не заполнен EKN.");
        ArticleProductionRepository.RequireEkn(ekn);
        using var q=Command(c,"SELECT ProductEKN FROM dbo.LabelData WITH(UPDLOCK,HOLDLOCK) WHERE ProductEKN=@ekn",tx);
        q.Parameters.Add("@ekn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=ekn;
        return (string?)await q.ExecuteScalarAsync(ct);
    }
    private static async Task<int> StoreArticleInTransactionAsync(SqlConnection c,SqlTransaction tx,ArticleRecord article,string? existing,CancellationToken ct,bool explicitErpRefresh=false) {
        string sql=existing is null?"INSERT dbo.LabelData("+ErpArticleColumns.LocalList+",cached_utc) VALUES("+ArticleValues+",@cached)":
            "UPDATE dbo.LabelData SET "+ArticleUpdates+",cached_utc=@cached"+
            (explicitErpRefresh?",local_fields=JSON_MODIFY(local_fields,'$.__packlabelling_manual',NULL)":"")+
            " WHERE ProductEKN=@existing AND cached_utc<=@cached"+
            (explicitErpRefresh?"":" AND JSON_VALUE(local_fields,'$.__packlabelling_manual') IS NULL");
        using var q=Command(c,sql,tx);
        AddArticleParameters(q,article);
        if(existing is not null)q.Parameters.Add("@existing",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=existing;
        return await q.ExecuteNonQueryAsync(ct);
    }
}
