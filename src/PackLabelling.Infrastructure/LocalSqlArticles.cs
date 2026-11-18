using System.Collections.Immutable;
using System.Globalization;
using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed partial class LocalSqlRepository : IArticleStore, ILocalArticleCatalog, IManualArticleCatalog,IEditableArticleCatalog {
    public async Task<ArticleEditView> ReadArticleForEditAsync(string code,CancellationToken ct) {
        ArticleProductionRepository.RequireCode(code);
        return ManualArticles.ForEdit(await ReadArticleAsync(code,ct)??throw new InvalidOperationException("Артикул удалён или не найден. Обновите список."));
    }
    public async Task UpdateLocalArticleAsync(string code,string expectedVersion,ManualArticleDraft draft,CancellationToken ct) {
        ArticleProductionRepository.RequireCode(code);var updated=ManualArticles.Validate(draft,allowMissingEkn:true);
        if(updated.Code!=code)throw new InvalidOperationException("Код существующего артикула менять нельзя. Создайте новый артикул.");
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var current=await ReadArticleInTransactionAsync(c,tx,code,ct,locked:true)??throw new InvalidOperationException("Артикул удалён. Обновите список.");
        if(ManualArticles.Version(current)!=expectedVersion)throw new InvalidOperationException("Артикул изменился после открытия. Закройте редактор, обновите список и повторите правку.");
        if(current.Ekn is not null&&current.Ekn!=updated.Ekn)throw new InvalidOperationException("EKN существующего артикула менять нельзя.");
        if(current.Fields.Where(p=>!ManualArticles.IsBatchField(p.Key)).SequenceEqual(updated.Fields)){await tx.CommitAsync(ct);return;}
        if(await FindArticleForRefreshAsync(c,tx,updated,ct)!=code)throw new InvalidOperationException("EKN уже принадлежит другому артикулу.");
        var local=ArticleLocalFields(current.LocalFields);
        await using var save=Command(c,"UPDATE dbo.LabelData SET "+ArticleUpdates+",cached_utc=@cached,local_fields=@local WHERE ProductCode=@existing",tx);
        AddArticleParameters(save,updated);
        save.Parameters.Add("@existing",SqlDbType.NVarChar,8).Value=code;
        save.Parameters.Add("@local",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(local,WireJson.Options);
        if(await save.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Артикул не сохранён. Обновите список.");
        if(current.Ekn is null&&updated.Ekn is {} ekn)await LinkLegacyBatchesAsync(c,tx,code,ekn,ct);
        using var clear=Command(c,"UPDATE marking.batches SET is_active=0 WHERE is_active=1 AND "+BatchIdentity,tx);
        AddBatchIdentity(clear,updated);
        await clear.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
    public async Task CreateManualArticleAsync(ManualArticleDraft draft,CancellationToken ct) {
        var article=ManualArticles.Validate(draft);
        await using var connection=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(await FindArticleForRefreshAsync(connection,tx,article,ct) is not null)
            throw new InvalidOperationException("Артикул с таким EKN или кодом уже существует.");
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

    public async Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        return await ReadArticleInTransactionAsync(c,null,code,ct);
    }
    public async Task<ArticleRecord?> ReadArticleByEknAsync(string ekn,CancellationToken ct) {
        ArticleProductionRepository.RequireEkn(ekn);
        await using var c=await OpenAsync(ct);
        return await ReadArticleInTransactionAsync(c,null,ekn,ct,byEkn:true);
    }
    private const string ArticleBatchLink = "b.product_ekn=NULLIF(a.ProductEKN,N'') COLLATE Latin1_General_100_BIN2 OR (b.product_ekn IS NULL AND b.product_code=a.ProductCode)";
    private static readonly string ArticleProjection=string.Join(",",ErpArticleColumns.Local.Select(c=>"a.["+c.Name+"]"));
    private static async Task<ArticleRecord?> ReadArticleInTransactionAsync(SqlConnection c,SqlTransaction? tx,string key,CancellationToken ct,bool locked=false,bool byEkn=false) {
        string filter=byEkn?"a.ProductEKN COLLATE Latin1_General_100_BIN2=@key":"a.ProductCode=@key";
        string lookup="OUTER APPLY (SELECT TOP(1) b.* FROM marking.batches b WHERE "+ArticleBatchLink+" ORDER BY b.recorded_utc DESC,b.id DESC) b";
        return await ReadArticleRowAsync(c,tx,lookup,filter,key,byEkn,locked,ct);
    }
    private static async Task<ArticleRecord?> ReadArticleRowAsync(SqlConnection c,SqlTransaction? tx,string lookup,string filter,string? key,bool byEkn,bool locked,CancellationToken ct) {
        await using var q=Command(c,"SELECT TOP(2) "+ArticleProjection+",a.cached_utc,a.local_fields,b.batch_number,b.batch_date,b.confirmation,b.is_active FROM dbo.LabelData a "+
            (locked?"WITH(UPDLOCK,HOLDLOCK) ":"")+lookup+" WHERE "+filter,tx);
        if(key is not null)q.Parameters.Add("@key",SqlDbType.NVarChar,byEkn?6:8).Value=key;
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        var fields=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
        for(int i=0;i<ErpArticleColumns.Local.Length;i++) {
            var column=ErpArticleColumns.Local[i];
            fields[column.Name]=r.IsDBNull(i)?null:column.Type=="int"?r.GetInt32(i).ToString(CultureInfo.InvariantCulture):r.GetString(i);
        }
        int count=ErpArticleColumns.Local.Length;
        fields["BatchNumber"]=r.IsDBNull(count+2)?null:r.GetInt32(count+2).ToString(CultureInfo.InvariantCulture);
        fields["BatchDate"]=r.IsDBNull(count+3)?null:r.GetDateTime(count+3).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var local=ArticleLocalFields(LabelFieldsConverter.Parse(r.GetString(count+1))??ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal));
        if(!r.IsDBNull(count+4))local=local.SetItem(BatchCoordinator.MetadataKey,r.GetString(count+4));
        if(!r.IsDBNull(count+5)&&r.GetBoolean(count+5))local=local.SetItem(BatchCoordinator.ActiveKey,"1");
        var article=new ArticleRecord(fields.ToImmutable(),local,Utc(r.GetDateTime(count)));
        if(await r.ReadAsync(ct))throw new InvalidDataException("В локальной базе несколько артикулов с одним EKN. Уточните EKN в каталоге.");
        return article;
    }
    private static ImmutableSortedDictionary<string,string> ArticleLocalFields(ImmutableSortedDictionary<string,string> fields)=>
        fields.Remove(BatchCoordinator.MetadataKey).Remove(BatchCoordinator.ActiveKey);
    public async Task StoreArticleAsync(ArticleRecord article,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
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
        if(article.Ekn is {} ekn)ArticleProductionRepository.RequireEkn(ekn);
        using var q=Command(c,"SELECT ProductCode,ProductEKN FROM dbo.LabelData WITH(UPDLOCK,HOLDLOCK) WHERE ProductCode=@code OR ProductEKN COLLATE Latin1_General_100_BIN2=@ekn",tx);
        AddBatchIdentity(q,article);
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        string code=r.GetString(0);
        string? existingEkn=r.IsDBNull(1)?null:r.GetString(1).Trim();
        if(await r.ReadAsync(ct))throw new InvalidOperationException("Код артикула и EKN относятся к разным строкам или EKN дублируется.");
        if(!string.IsNullOrEmpty(existingEkn)&&existingEkn!=article.Ekn)throw new InvalidOperationException("У артикула уже сохранён другой EKN.");
        return code;
    }
    private static async Task<int> StoreArticleInTransactionAsync(SqlConnection c,SqlTransaction tx,ArticleRecord article,string? existing,CancellationToken ct) {
        string sql=existing is null?"INSERT dbo.LabelData("+ErpArticleColumns.LocalList+",cached_utc) VALUES("+ArticleValues+",@cached)":
            "UPDATE dbo.LabelData SET "+ArticleUpdates+",cached_utc=@cached WHERE ProductCode=@existing AND cached_utc<=@cached AND JSON_VALUE(local_fields,'$.__packlabelling_manual') IS NULL";
        using var q=Command(c,sql,tx);
        AddArticleParameters(q,article);
        if(existing is not null)q.Parameters.Add("@existing",SqlDbType.NVarChar,8).Value=existing;
        int count=await q.ExecuteNonQueryAsync(ct);
        if(count==1&&existing is not null&&article.Ekn is {} ekn)await LinkLegacyBatchesAsync(c,tx,existing,ekn,ct);
        return count;
    }
    private static async Task LinkLegacyBatchesAsync(SqlConnection c,SqlTransaction tx,string code,string ekn,CancellationToken ct) {
        using var q=Command(c,"UPDATE marking.batches SET product_ekn=@ekn,confirmation=JSON_MODIFY(confirmation,'$.productEkn',@ekn) WHERE product_ekn IS NULL AND product_code=@code",tx);
        q.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=code;
        q.Parameters.Add("@ekn",SqlDbType.NVarChar,6).Value=ekn;
        await q.ExecuteNonQueryAsync(ct);
    }
}
