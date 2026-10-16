using System.Collections.Immutable;
using System.Globalization;
using NpgsqlTypes;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed partial class PostgresRepository : IArticleStore {
    public async Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT "+ErpArticleColumns.PgList+",cached_utc,local_fields::text FROM marking.articles WHERE \"ProductCode\"=@code");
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
        var columns=ErpArticleColumns.All;
        string values=string.Join(",",columns.Select((_,i)=>"@p"+i));
        string updates=string.Join(",",columns.Where(c=>c.Name!="ProductCode").Select(c=>"\""+c.Name+"\"=EXCLUDED.\""+c.Name+"\""));
        await using var q=Command(c,"INSERT INTO marking.articles("+ErpArticleColumns.PgList+",cached_utc) VALUES("+values+",@cached) ON CONFLICT(\"ProductCode\") DO UPDATE SET "+updates+",cached_utc=EXCLUDED.cached_utc WHERE marking.articles.cached_utc<=EXCLUDED.cached_utc");
        for(int i=0;i<columns.Length;i++) {
            var column=columns[i];string? value=article.Fields.GetValueOrDefault(column.Name);
            var type=column.Type switch{"int"=>NpgsqlDbType.Integer,"date"=>NpgsqlDbType.Date,_=>NpgsqlDbType.Varchar};
            object data=value is null?DBNull.Value:column.Type switch {
                "int"=>int.Parse(value,CultureInfo.InvariantCulture),
                "date"=>DateOnly.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture),_=>value
            };
            q.Parameters.AddWithValue("p"+i,type,data);
        }
        q.Parameters.AddWithValue("cached",article.CachedUtc.UtcDateTime);
        await q.ExecuteNonQueryAsync(ct);
    }
}
