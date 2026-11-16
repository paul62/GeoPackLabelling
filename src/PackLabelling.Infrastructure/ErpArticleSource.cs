using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;
public sealed class ErpArticleSource(string connectionString,string tableName="dbo.BF_LabelData") : IErpArticleSource,ICurrentErpArticleSource {
    private readonly string _table=QuoteTable(tableName);
    internal static string QuoteTable(string table) {
        if(!System.Text.RegularExpressions.Regex.IsMatch(table,@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\.[A-Za-z_][A-Za-z0-9_]{0,127}\z"))
            throw new ArgumentException("ErpArticles.TableName: требуется имя schema.table без SQL-выражений.");
        return string.Join(".",table.Split('.').Select(part=>"["+part+"]"));
    }
    public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
        ArticleProductionRepository.RequireCode(code);
        return ReadAsync(code,ct);
    }
    public Task<ArticleRecord?> ReadCurrentArticleAsync(CancellationToken ct)=>ReadAsync(null,ct);
    private async Task<ArticleRecord?> ReadAsync(string? code,CancellationToken ct) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(3000);
        bool connected=false;
        try {
            var settings=new SqlConnectionStringBuilder(connectionString){ConnectTimeout=3};
            await using var c=new SqlConnection(settings.ConnectionString);await c.OpenAsync(deadline.Token);connected=true;
            // Older ERP installations need not add the optional QR field immediately.
            using var metadata=new SqlCommand("SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(@table) AND name=N'QRErrorCorrection'",c){CommandTimeout=2};
            metadata.Parameters.AddWithValue("@table",_table);
            bool hasProtection=Convert.ToInt32(await metadata.ExecuteScalarAsync(deadline.Token),CultureInfo.InvariantCulture)>0;
            string columns=hasProtection?ErpArticleColumns.SqlList:ErpArticleColumns.SqlList.Replace("[QRErrorCorrection]","CAST(NULL AS nvarchar(1)) AS [QRErrorCorrection]",StringComparison.Ordinal);
            using var q=new SqlCommand("SELECT TOP(2) "+columns+" FROM "+_table+(code is null?"":" WHERE ProductCode=@code"),c){CommandTimeout=2};
            if(code is not null)q.Parameters.Add("@code",SqlDbType.Char,8).Value=code;
            var fetched=DateTimeOffset.UtcNow;
            await using var r=await q.ExecuteReaderAsync(deadline.Token);
            if(!await r.ReadAsync(deadline.Token))return null;
            var fields=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
            for(int i=0;i<ErpArticleColumns.All.Length;i++) {
                var column=ErpArticleColumns.All[i];
                fields[column.Name]=r.IsDBNull(i)?null:column.Type switch {
                    "date"=>r.GetDateTime(i).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    "int"=>r.GetInt32(i).ToString(CultureInfo.InvariantCulture),
                    _=>r.GetString(i).TrimEnd(' ')
                };
            }
            if(fields.GetValueOrDefault("QRErrorCorrection") is {Length:>0} level&&level is not ("L" or "M" or "Q" or "H"))
                throw new InvalidDataException("ERP QRErrorCorrection: допустимы L, M, Q или H.");
            if(await r.ReadAsync(deadline.Token))throw new InvalidDataException(code is null?"В ERP несколько текущих строк. Уточните текущую продукцию в 1С или выберите локальный артикул.":"В ERP несколько строк с ProductCode="+code+". Нужен однозначный артикул.");
            return new(fields.ToImmutable(),ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal),fetched);
        } catch(OperationCanceledException ex) when(!ct.IsCancellationRequested){throw new ErpUnavailableException("ERP не ответила вовремя.",ex);}
          catch(SqlException ex) when(ex.Errors.Cast<SqlError>().Any(e=>e.Number is -2 or 2 or 53 or 64 or 121 or 233 or 258 or 10053 or 10054 or 10060 or 11001 or 40197 or 40501 or 40613) || (!connected && ex.Number is 0 or -1)) {
            throw new ErpUnavailableException("Нет связи с ERP.",ex);
        }
    }
}

