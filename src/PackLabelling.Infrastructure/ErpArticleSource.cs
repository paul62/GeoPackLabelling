using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PackLabelling.Core;
using PackLabelling.Contracts;
using PackLabelling.Labels;

namespace PackLabelling.Infrastructure;
public sealed class ErpArticleSource(string connectionString,string tableName="dbo.BF_LabelData",
    string rollTemplateColumn="LabelTemplate",string palletTemplateColumn="PalletLabelTemplate") : IErpArticleSource,ICurrentErpArticleSource {
    private readonly string _table=QuoteTable(tableName);
    internal static string QuoteTable(string table,string setting="ErpArticles.TableName") {
        if(!System.Text.RegularExpressions.Regex.IsMatch(table,@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\.[A-Za-z_][A-Za-z0-9_]{0,127}\z"))
            throw new ArgumentException(setting+": укажите схему и имя таблицы через точку.");
        return string.Join(".",table.Split('.').Select(part=>"["+part+"]"));
    }
    public async Task CheckAccessAsync(CancellationToken ct) {
        var settings=new SqlConnectionStringBuilder(connectionString){ConnectTimeout=3};
        await using var connection=new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        string columns=await ErpArticleColumns.ProjectionAsync(connection,_table,ct,rollTemplateColumn:rollTemplateColumn,palletTemplateColumn:palletTemplateColumn);
        using var select=new SqlCommand("SELECT TOP(0) "+columns+" FROM "+_table,connection){CommandTimeout=3};
        await using var reader=await select.ExecuteReaderAsync(ct);
    }
    public Task<ArticleRecord?> ReadArticleAsync(string code,CancellationToken ct) {
        ArticleProductionRepository.RequireEkn(code);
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
            string columns=await ErpArticleColumns.ProjectionAsync(c,_table,deadline.Token,true,rollTemplateColumn,palletTemplateColumn);
            using var q=new SqlCommand("SELECT TOP(2) "+columns+" FROM "+_table+(code is null?"":" WHERE ProductEKN COLLATE Latin1_General_100_BIN2=@code"),c){CommandTimeout=2};
            if(code is not null)q.Parameters.Add("@code",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=code;
            var fetched=DateTimeOffset.UtcNow;
            await using var r=await q.ExecuteReaderAsync(deadline.Token);
            if(!await r.ReadAsync(deadline.Token))return null;
            var fields=ImmutableSortedDictionary.CreateBuilder<string,string?>(StringComparer.Ordinal);
            for(int i=0;i<ErpArticleColumns.All.Length;i++) {
                var column=ErpArticleColumns.All[i];
                fields[column.Name]=r.IsDBNull(i)?null:column.Type switch {
                    "date"=>r.GetDateTime(i).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    "int"=>r.GetInt32(i).ToString(CultureInfo.InvariantCulture),
                    _ when column.Name=="ProductEKN"=>r.GetString(i).Trim() is {Length:>0} ekn?ekn:null,
                    _ when column.Name is "EANCodeSingle" or "EANCodeGroup"=>CompleteEan(r.GetString(i)),
                    _=>r.GetString(i).TrimEnd(' ')
                };
            }
            if(fields.GetValueOrDefault("QRErrorCorrection") is {Length:>0} level&&level is not ("L" or "M" or "Q" or "H"))
                throw new InvalidDataException("1С QRErrorCorrection: допустимы L, M, Q или H.");
            DateTime? timestamp=r.IsDBNull(ErpArticleColumns.All.Length)?null:r.GetDateTime(ErpArticleColumns.All.Length);
            if(await r.ReadAsync(deadline.Token))throw new InvalidDataException(code is null?"В 1С несколько текущих строк. Создайте или смените партию в 1С.":"В 1С несколько строк с EKN="+code+". Нужен однозначный артикул.");
            if(fields.GetValueOrDefault("ProductEKN") is not {} eknValue)throw new InvalidDataException("В 1С не заполнен EKN.");
            ArticleProductionRepository.RequireEkn(eknValue);
            return new(fields.ToImmutable(),ImmutableSortedDictionary.Create<string,string>(StringComparer.Ordinal),fetched){BatchTimeLocal=timestamp};
        } catch(OperationCanceledException ex) when(!ct.IsCancellationRequested){throw new ErpUnavailableException("1С не ответила вовремя.",ex);}
          catch(SqlException ex) when(!connected||ex.Errors.Cast<SqlError>().Any(e=>e.Number is -2 or 2 or 53 or 64 or 121 or 233 or 258 or 10053 or 10054 or 10060 or 11001 or 40197 or 40501 or 40613)) {
            throw new ErpUnavailableException("Нет связи с 1С.",ex);
        }
    }

    private static string CompleteEan(string value) {
        string digits=value.TrimEnd(' ');
        return MxlConverter.TryCompleteEan13(digits)??digits;
    }
}

