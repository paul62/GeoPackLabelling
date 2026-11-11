using System.Collections.Immutable;
using System.Globalization;
using System.Data;
using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed partial class LocalSqlRepository : IArticleStore, ILocalArticleCatalog, IManualArticleCatalog,IEditableArticleCatalog {
    public async Task<ArticleEditView> ReadArticleForEditAsync(string code,CancellationToken ct) {
        ArticleProductionRepository.RequireCode(code);
        return ManualArticles.ForEdit(await ReadArticleAsync(code,ct)??throw new InvalidOperationException("Артикул удалён или не найден. Обновите список."));
    }
    public async Task UpdateLocalArticleAsync(string code,string expectedVersion,ManualArticleDraft draft,CancellationToken ct) {
        ArticleProductionRepository.RequireCode(code);var updated=ManualArticles.Validate(draft);
        if(updated.Code!=code)throw new InvalidOperationException("Код существующего артикула менять нельзя. Создайте новый артикул.");
        await using var c=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var current=await ReadArticleInTransactionAsync(c,tx,code,ct,locked:true)??throw new InvalidOperationException("Артикул удалён. Обновите список.");
        if(ManualArticles.Version(current)!=expectedVersion)throw new InvalidOperationException("Артикул изменился после открытия. Закройте редактор, обновите список и повторите правку.");
        if(current.Fields.SequenceEqual(updated.Fields)){await tx.CommitAsync(ct);return;}
        // A catalog edit never rewrites frozen jobs or the in-memory production
        // snapshot. Changed fields require a new explicit batch confirmation.
        var local=current.LocalFields.Remove(BatchCoordinator.ActiveKey).Remove(BatchCoordinator.MetadataKey);
        string fields=string.Join(",",ErpArticleColumns.All.Select((column,i)=>(column,i)).Where(p=>p.column.Name!="ProductCode").Select(p=>"["+p.column.Name+"]=@p"+p.i));
        await using var save=Command(c,"UPDATE dbo.LabelData SET "+fields+",cached_utc=@cached,local_fields=@local WHERE ProductCode=@code",tx);
        for(int i=0;i<ErpArticleColumns.All.Length;i++) {
            var field=ErpArticleColumns.All[i];string? value=updated.Fields[field.Name];
            var parameter=save.Parameters.Add("@p"+i,field.Type switch{"int"=>SqlDbType.Int,"date"=>SqlDbType.Date,_=>SqlDbType.NVarChar});
            if(field.Length>0)parameter.Size=field.Length;
            parameter.Value=value is null?DBNull.Value:field.Type switch{"int"=>int.Parse(value,CultureInfo.InvariantCulture),"date"=>DateOnly.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue),_=>value};
        }
        save.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=code;
        save.Parameters.Add("@cached",SqlDbType.DateTime2).Value=updated.CachedUtc.UtcDateTime;
        save.Parameters.Add("@local",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(local,WireJson.Options);
        if(await save.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Артикул не сохранён. Обновите список.");
        await tx.CommitAsync(ct);
    }
    public async Task CreateManualArticleAsync(ManualArticleDraft draft,CancellationToken ct) {
        var article=ManualArticles.Validate(draft);
        await using var connection=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using(var exists=Command(connection,"SELECT 1 FROM dbo.LabelData WITH(UPDLOCK,HOLDLOCK) WHERE ProductCode=@code",tx)) {
            exists.Parameters.Add("@code",SqlDbType.NVarChar,8).Value=article.Code;
            if(await exists.ExecuteScalarAsync(ct) is not null)throw new InvalidOperationException("Артикул с таким кодом уже существует: "+article.Code+".");
        }
        var columns=ErpArticleColumns.All;
        await using var save=Command(connection,"INSERT dbo.LabelData("+ErpArticleColumns.SqlList+",cached_utc,local_fields) VALUES("+string.Join(",",columns.Select((_,i)=>"@p"+i))+",@cached,@local)",tx);
        for(int i=0;i<columns.Length;i++) {
            var field=columns[i];string? value=article.Fields[field.Name];
            var parameter=save.Parameters.Add("@p"+i,field.Type switch{"int"=>SqlDbType.Int,"date"=>SqlDbType.Date,_=>SqlDbType.NVarChar});
            if(field.Length>0)parameter.Size=field.Length;
            parameter.Value=value is null?DBNull.Value:field.Type switch{"int"=>int.Parse(value,CultureInfo.InvariantCulture),"date"=>DateOnly.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue),_=>value};
        }
        save.Parameters.Add("@cached",SqlDbType.DateTime2).Value=article.CachedUtc.UtcDateTime;
        save.Parameters.Add("@local",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(article.LocalFields,WireJson.Options);
        await save.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
    public async Task<ArticleTablePage> ListArticlesAsync(int offset,int pageSize,CancellationToken ct) {
        if(offset<0 || pageSize is <1 or >200)throw new ArgumentOutOfRangeException(nameof(pageSize));
        await using var c=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using var totalQuery=Command(c,"SELECT COUNT_BIG(*) FROM dbo.LabelData",tx);
        long total=Convert.ToInt64(await totalQuery.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture);
        await using var query=Command(c,"SELECT * FROM dbo.LabelData ORDER BY [ProductCode] OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY",tx);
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
    private static async Task<ArticleRecord?> ReadArticleInTransactionAsync(Microsoft.Data.SqlClient.SqlConnection c,Microsoft.Data.SqlClient.SqlTransaction? tx,string code,CancellationToken ct,bool locked=false) {
        await using var q=Command(c,"SELECT "+ErpArticleColumns.SqlList+",cached_utc,local_fields FROM dbo.LabelData "+(locked?"WITH(UPDLOCK,HOLDLOCK) ":"")+"WHERE [ProductCode]=@code",tx);
        q.Parameters.AddWithValue("code",code);
        await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return null;
        var fields=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
        for(int i=0;i<ErpArticleColumns.All.Length;i++) {
            var column=ErpArticleColumns.All[i];
            fields[column.Name]=r.IsDBNull(i)?null:column.Type switch {
                "date"=>DateOnly.FromDateTime(r.GetDateTime(i)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                "int"=>r.GetInt32(i).ToString(CultureInfo.InvariantCulture),_=>r.GetString(i)
            };
        }
        int count=ErpArticleColumns.All.Length;
        return new(fields.ToImmutable(),LabelFieldsConverter.Parse(r.GetString(count+1))??ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal),Utc(r.GetDateTime(count)));
    }
    public async Task StoreArticleAsync(ArticleRecord article,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(Microsoft.Data.SqlClient.SqlTransaction)await c.BeginTransactionAsync(ct);
        await StoreArticleInTransactionAsync(c,tx,article,ct);await tx.CommitAsync(ct);
    }
    private static async Task<int> StoreArticleInTransactionAsync(Microsoft.Data.SqlClient.SqlConnection c,Microsoft.Data.SqlClient.SqlTransaction tx,ArticleRecord article,CancellationToken ct) {
        var columns=ErpArticleColumns.All;
        string values=string.Join(",",columns.Select((_,i)=>"@p"+i));
        string updates=string.Join(",",columns.Select((c,i)=>(c,i)).Where(x=>x.c.Name!="ProductCode").Select(x=>"["+x.c.Name+"]=@p"+x.i));
        await using var q=Command(c,"IF EXISTS(SELECT 1 FROM dbo.LabelData WITH(UPDLOCK,HOLDLOCK) WHERE [ProductCode]=@code) UPDATE dbo.LabelData SET "+updates+",cached_utc=@cached WHERE [ProductCode]=@code AND cached_utc<=@cached AND JSON_VALUE(local_fields,'$.__packlabelling_manual') IS NULL; ELSE INSERT INTO dbo.LabelData("+ErpArticleColumns.SqlList+",cached_utc) VALUES("+values+",@cached);",tx);
        for(int i=0;i<columns.Length;i++) {
            var column=columns[i];string? value=article.Fields.GetValueOrDefault(column.Name);
            var type=column.Type switch{"int"=>SqlDbType.Int,"date"=>SqlDbType.Date,_=>SqlDbType.NVarChar};
            object data=value is null?DBNull.Value:column.Type switch {
                "int"=>int.Parse(value,CultureInfo.InvariantCulture),
                "date"=>DateOnly.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue),_=>value
            };
            var parameter=q.Parameters.Add("p"+i,type);if(column.Length>0)parameter.Size=column.Length;parameter.Value=data;
        }
        q.Parameters.AddWithValue("code",article.Code);q.Parameters.Add("cached",SqlDbType.DateTime2).Value=article.CachedUtc.UtcDateTime;
        return await q.ExecuteNonQueryAsync(ct);
    }
}


