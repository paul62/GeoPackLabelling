using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

internal sealed record PrintedRollLabel(PrintedRollBatch Batch,string ProductCode,string Roll,string Qr,DateTime ProduceDate) {
    internal static PrintedRollLabel? From(ReplicatedPrintJob row,TimeZoneInfo productionZone) {
        var unit=row.Job.Unit;
        var fields=unit.LabelFields;
        if(row.Job.Stage!=JobStage.Applied||row.Job.Marker!=MarkerId.Roll||unit.Kind!=UnitKind.Roll||row.PrintedUtc is not {} printed||
            fields is null||fields.GetValueOrDefault("QREnabled")?.ToLowerInvariant() is not ("1" or "true")||
            (row.Qr??fields.GetValueOrDefault("УникКод"))?.Trim() is not {Length:QrRules.Length} qr)return null;
        string ekn=fields.GetValueOrDefault("ProductEKN")?.Trim() is {Length:>0} savedEkn?savedEkn:unit.Product.Code;
        ArticleProductionRepository.RequireStoredEkn(ekn);
        if(!int.TryParse(unit.Product.Batch,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number<1||
            unit.Product.BatchDate==DateOnly.MinValue)
            throw new InvalidDataException("У напечатанного рулона "+unit.Number+" отсутствует партия.");
        string code=fields.GetValueOrDefault("ProductCode")?.Trim() is {Length:>0} saved?saved:unit.Product.Code;
        DateTime produced;
        if(row.AppliedUtc is {} applied) {
            produced=TimeZoneInfo.ConvertTime(applied,productionZone).DateTime;
        } else {
            // Older completed jobs sometimes have no application timestamp.
            var date=DateOnly.TryParseExact(fields.GetValueOrDefault("ProduceDate"),"yyyy-MM-dd",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var savedDate)&&savedDate!=DateOnly.MinValue
                ?savedDate:DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(printed,productionZone).DateTime);
            produced=date.ToDateTime(TimeOnly.MinValue);
        }
        return new(new(ekn,number,unit.Product.BatchDate),code,unit.Number,qr,produced);
    }
}

internal enum PrintedRollWrite { Added, Existing, Conflict }

internal sealed class PrintedRollStore(string connectionString,string tableName) {
    private readonly string _table=ErpArticleSource.QuoteTable(tableName,"Таблица напечатанных рулонов");
    private const string BatchDateSql="COALESCE(TRY_CONVERT(date,BatchDate,104),TRY_CONVERT(date,BatchDate,23),TRY_CONVERT(date,BatchDate,112))";
    private const string EknSql="RTRIM(CONVERT(nvarchar(128),ProductEKN)) COLLATE Latin1_General_100_BIN2";
    private const string QrSql="QRCode COLLATE Latin1_General_100_BIN2";

    internal async Task<SqlConnection> OpenAsync(CancellationToken ct) {
        var settings=new SqlConnectionStringBuilder(connectionString){ConnectTimeout=3};
        var connection=new SqlConnection(settings.ConnectionString);
        try {await connection.OpenAsync(ct);return connection;}
        catch {await connection.DisposeAsync();throw;}
    }

    internal async Task CheckAccessAsync(SqlConnection connection,CancellationToken ct) {
        using var select=new SqlCommand("SELECT TOP(0) ProductCode,ProductEKN,QREnabled,QRCode,BatchNumber,BatchDate,ProduceDate,RollNumber,Registered FROM "+_table,connection){CommandTimeout=4};
        await using var reader=await select.ExecuteReaderAsync(ct);
    }

    internal async Task<string[]> ReadBatchAsync(SqlConnection connection,PrintedRollBatch batch,CancellationToken ct) {
        using var select=new SqlCommand("SELECT QRCode FROM "+_table+" WHERE "+EknSql+
            "=@ekn AND TRY_CONVERT(int,BatchNumber)=@number AND "+BatchDateSql+
            "=@date AND TRY_CONVERT(int,QREnabled)=1 AND NULLIF(LTRIM(RTRIM(QRCode)),'') IS NOT NULL",connection){CommandTimeout=15};
        BindBatch(select,batch);
        await using var reader=await select.ExecuteReaderAsync(ct);
        var rows=new List<string>();
        while(await reader.ReadAsync(ct))rows.Add(reader.GetString(0).Trim());
        return rows.ToArray();
    }

    internal async Task<PrintedRollWrite> WriteAsync(SqlConnection connection,PrintedRollLabel label,CancellationToken ct) {
        await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        int matches=await CountQrAsync(connection,label.Qr,ct,transaction);
        if(matches!=0) {
            await transaction.CommitAsync(ct);
            return matches==1?PrintedRollWrite.Existing:PrintedRollWrite.Conflict;
        }
        using(var insert=new SqlCommand("INSERT INTO "+_table+
            " (ProductCode,ProductEKN,QREnabled,QRCode,BatchNumber,BatchDate,ProduceDate,RollNumber,Registered)"+
            " VALUES (@code,@ekn,1,@qr,@number,@date,@produced,@roll,0)",connection,transaction){CommandTimeout=8}) {
            BindBatch(insert,label.Batch);
            insert.Parameters.Add("@code",SqlDbType.NVarChar,128).Value=label.ProductCode;
            insert.Parameters.Add("@qr",SqlDbType.NVarChar,QrRules.Length).Value=label.Qr;
            insert.Parameters.Add("@produced",SqlDbType.DateTime2).Value=label.ProduceDate;
            insert.Parameters.Add("@roll",SqlDbType.NVarChar,64).Value=label.Roll;
            await insert.ExecuteNonQueryAsync(ct);
        }
        if(await CountQrAsync(connection,label.Qr,ct,transaction)!=1)
            throw new InvalidOperationException("QR не подтверждён в удалённой БД.");
        await transaction.CommitAsync(ct);
        return PrintedRollWrite.Added;
    }

    internal async Task<int> CountQrAsync(SqlConnection connection,string qr,CancellationToken ct,SqlTransaction? transaction=null) {
        string locks=transaction is null?"":" WITH(UPDLOCK,HOLDLOCK)";
        using var check=new SqlCommand("SELECT COUNT(*) FROM (SELECT TOP(2) 1 AS found FROM "+_table+
            locks+" WHERE "+QrSql+"=@qr) AS matches",connection,transaction){CommandTimeout=8};
        check.Parameters.Add("@qr",SqlDbType.NVarChar,QrRules.Length).Value=qr;
        return (int)(await check.ExecuteScalarAsync(ct))!;
    }

    internal async Task<Dictionary<string,long>> FindQrCountsAsync(SqlConnection connection,IEnumerable<string> codes,CancellationToken ct) {
        var counts=new Dictionary<string,long>(StringComparer.Ordinal);
        foreach(var page in codes.Distinct(StringComparer.Ordinal).Chunk(256)) {
            using var select=new SqlCommand {Connection=connection,CommandTimeout=8};
            for(int i=0;i<page.Length;i++)select.Parameters.Add("@qr"+i,SqlDbType.NVarChar,QrRules.Length).Value=page[i];
            string values=string.Join(",",select.Parameters.Cast<SqlParameter>().Select(parameter=>parameter.ParameterName));
            select.CommandText=$"SELECT {QrSql},COUNT_BIG(*) FROM {_table} WHERE {QrSql} IN ({values}) GROUP BY {QrSql}";
            await using var result=await select.ExecuteReaderAsync(ct);
            while(await result.ReadAsync(ct))counts[result.GetString(0).TrimEnd(' ')]=result.GetInt64(1);
        }
        return counts;
    }

    private static void BindBatch(SqlCommand command,PrintedRollBatch batch) {
        command.Parameters.Add("@ekn",SqlDbType.NVarChar,ArticleFields.EknMaxLength).Value=batch.Ekn;
        command.Parameters.Add("@number",SqlDbType.Int).Value=batch.Number;
        command.Parameters.Add("@date",SqlDbType.Date).Value=batch.Date.ToDateTime(TimeOnly.MinValue);
    }
}
