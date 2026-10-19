using System.Collections.Immutable;
using System.Globalization;
using System.Data;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed partial class LocalSqlRepository : IArticleStore, ILocalArticleCatalog {
    public async Task<ArticleTablePage> ListArticlesAsync(int offset,int pageSize,CancellationToken ct) {
        if(offset<0 || pageSize is <1 or >200)throw new ArgumentOutOfRangeException(nameof(pageSize));
        await using var c=await OpenAsync(ct);
        await using var totalQuery=Command(c,"SELECT COUNT_BIG(*) FROM marking.articles");
        long total=Convert.ToInt64(await totalQuery.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture);
        await using var query=Command(c,"SELECT * FROM marking.articles ORDER BY [ProductCode] OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY");
        query.Parameters.Add("@offset",SqlDbType.Int).Value=offset;
        query.Parameters.Add("@size",SqlDbType.Int).Value=pageSize;
        await using var r=await query.ExecuteReaderAsync(ct);
        string[] columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
        var rows=new List<string?[]>();
        while(await r.ReadAsync(ct)) {
            var values=new string?[r.FieldCount];
            for(int i=0;i<values.Length;i++)values[i]=r.IsDBNull(i)?null:r.GetValue(i) switch {
                DateTime date=>date.ToString("yyyy-MM-dd HH:mm:ss.fffffff",CultureInfo.InvariantCulture),
                object value=>Convert.ToString(value,CultureInfo.InvariantCulture)
            };
            rows.Add(values);
        }
        return new(total,offset,columns,rows.ToArray());
    }

    public async Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT "+ErpArticleColumns.SqlList+",cached_utc,local_fields FROM marking.articles WHERE [ProductCode]=@code");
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
        var columns=ErpArticleColumns.All;
        string values=string.Join(",",columns.Select((_,i)=>"@p"+i));
        string updates=string.Join(",",columns.Select((c,i)=>(c,i)).Where(x=>x.c.Name!="ProductCode").Select(x=>"["+x.c.Name+"]=@p"+x.i));
        await using var q=Command(c,"IF EXISTS(SELECT 1 FROM marking.articles WITH(UPDLOCK,HOLDLOCK) WHERE [ProductCode]=@code) UPDATE marking.articles SET "+updates+",cached_utc=@cached WHERE [ProductCode]=@code AND cached_utc<=@cached; ELSE INSERT INTO marking.articles("+ErpArticleColumns.SqlList+",cached_utc) VALUES("+values+",@cached);",tx);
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
        await q.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
}
