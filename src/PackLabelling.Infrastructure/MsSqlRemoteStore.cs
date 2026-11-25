using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

// Reads the existing MS SQL catalogue and accepts versioned replicas from each PC.
public sealed class MsSqlRemoteStore(string connectionString,bool readLabelFields=false,bool erpArticles=false,string erpTableName="dbo.BF_LabelData") : IRemoteProductionStore {
    private readonly string _erpTable=ErpArticleSource.QuoteTable(erpTableName);
    private string LabelFieldColumn=>readLabelFields?"u.LabelFieldsJson":"CAST(NULL AS nvarchar(max))";
    private async Task<SqlConnection> OpenAsync(CancellationToken ct) {
        var settings=new SqlConnectionStringBuilder(connectionString){ConnectTimeout=3};
        var c=new SqlConnection(settings.ConnectionString);
        try { await c.OpenAsync(ct);return c; } catch { await c.DisposeAsync();throw; }
    }
    private static SqlCommand Command(SqlConnection c,string sql,SqlTransaction? tx=null)=>new(sql,c,tx){CommandTimeout=5};
    private static void Text(SqlCommand q,string name,string value,int length)=>q.Parameters.Add(name,SqlDbType.NVarChar,length).Value=value;
    private static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));

    public async Task<bool> PingAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        using var q=Command(c,@"SELECT CASE WHEN OBJECT_ID(N'marking.StationPrintJobs',N'U') IS NOT NULL
 AND OBJECT_ID(N'marking.reserve_print_qr',N'P') IS NOT NULL
"+(erpArticles?" AND OBJECT_ID(@erpTable) IS NOT NULL":" AND OBJECT_ID(N'marking.Products',N'U') IS NOT NULL AND OBJECT_ID(N'marking.Units',N'U') IS NOT NULL")+
            (!erpArticles&&readLabelFields?" AND COL_LENGTH(N'marking.Units',N'LabelFieldsJson') IS NOT NULL":"")+" THEN 1 ELSE 0 END");
        if(erpArticles)q.Parameters.Add("@erpTable",SqlDbType.NVarChar,300).Value=_erpTable;
        if(Convert.ToInt32(await q.ExecuteScalarAsync(ct))!=1)return false;
        using(var target=Command(c,"SELECT TOP(0) Id,StationId,RequestKey,Marker,UnitJson,JobSequence,Stage,SourceRevision,CreatedUtc,UpdatedUtc,SentUtc,PrintedUtc,AppliedUtc,Error,QrCode,ManualApplied,ReplicatedUtc FROM marking.StationPrintJobs")) {
            await using var reader=await target.ExecuteReaderAsync(ct);
        }
        if(erpArticles) {
            // Verify the configured table/view and SELECT rights, not a hard-coded default.
            string columns=await ErpArticleColumns.ProjectionAsync(c,_erpTable,ct);
            using var source=Command(c,"SELECT TOP(0) "+columns+" FROM "+_erpTable);
            await using var reader=await source.ExecuteReaderAsync(ct);
        }
        return true;
    }
    public async Task<ReferenceBatch> ReadReferencesAsync(IReadOnlyList<string> productCodes,int unitLimitPerProduct,ReferenceDemand demand,CancellationToken ct) {
        if(erpArticles)return new([],[],DateTimeOffset.UtcNow);
        var products=new List<ProductData>();var units=new List<UnitData>();
        // Timestamp before the queries, so query duration never extends the offline validity window.
        var fetched=DateTimeOffset.UtcNow;
        await using var c=await OpenAsync(ct);
        foreach(string code in productCodes.Distinct()) {
            using(var q=Command(c,"SELECT Code,Name,Batch,BatchDate FROM marking.Products WHERE Code=@code")) {
                Text(q,"@code",code,64);
                await using var r=await q.ExecuteReaderAsync(ct);
                if(await r.ReadAsync(ct))products.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),DateOnly.FromDateTime(r.GetDateTime(3))));
            }
            using(var q=Command(c,$@"SELECT TOP(@limit) u.Kind,u.UnitNumber,u.LengthMetres,u.RollCount,p.Code,p.Name,p.Batch,p.BatchDate,{LabelFieldColumn}
FROM marking.Units u JOIN marking.Products p ON p.Code=u.ProductCode WHERE p.Code=@code
ORDER BY u.UnitNumber DESC,u.Kind")) {
                Text(q,"@code",code,64);q.Parameters.Add("@limit",SqlDbType.Int).Value=unitLimitPerProduct;
                await using var r=await q.ExecuteReaderAsync(ct);
                while(await r.ReadAsync(ct))units.Add(new((UnitKind)r.GetInt32(0),r.GetString(1),
                    new(r.GetString(4),r.GetString(5),r.GetString(6),DateOnly.FromDateTime(r.GetDateTime(7))),r.GetDecimal(2),r.GetInt32(3))
                    {LabelFields=r.IsDBNull(8)?null:LabelFieldsConverter.Parse(r.GetString(8))});
            }
        }
        foreach(string code in demand.ProductCodes.Except(productCodes)) {
            using var q=Command(c,"SELECT Code,Name,Batch,BatchDate FROM marking.Products WHERE Code=@code");
            Text(q,"@code",code,64);
            await using var r=await q.ExecuteReaderAsync(ct);
            if(await r.ReadAsync(ct))products.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),DateOnly.FromDateTime(r.GetDateTime(3))));
        }
        foreach(var wanted in demand.Units) {
            using var q=Command(c,$@"SELECT u.Kind,u.UnitNumber,u.LengthMetres,u.RollCount,p.Code,p.Name,p.Batch,p.BatchDate,{LabelFieldColumn}
FROM marking.Units u JOIN marking.Products p ON p.Code=u.ProductCode WHERE u.Kind=@kind AND u.UnitNumber=@number");
            q.Parameters.Add("@kind",SqlDbType.Int).Value=(int)wanted.Kind;Text(q,"@number",wanted.Number,64);
            await using var r=await q.ExecuteReaderAsync(ct);
            if(await r.ReadAsync(ct)) {
                var product=new ProductData(r.GetString(4),r.GetString(5),r.GetString(6),DateOnly.FromDateTime(r.GetDateTime(7)));
                products.Add(product);units.Add(new((UnitKind)r.GetInt32(0),r.GetString(1),product,r.GetDecimal(2),r.GetInt32(3))
                    {LabelFields=r.IsDBNull(8)?null:LabelFieldsConverter.Parse(r.GetString(8))});
            }
        }
        return new(products.GroupBy(p=>p.Code,StringComparer.Ordinal).Select(g=>g.Last()).ToArray(),
            units.GroupBy(u=>new UnitReference(u.Kind,u.Number)).Select(g=>g.Last()).ToArray(),fetched);
    }
    public async Task WriteJobsAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct) {
        if(records.Count==0)return;
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        foreach(var row in records.OrderBy(r=>r.Job.Id)) {
            using var q=Command(c,@"IF EXISTS(SELECT 1 FROM marking.StationPrintJobs WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id)
BEGIN
    IF EXISTS(SELECT 1 FROM marking.StationPrintJobs WHERE Id=@id AND
        (StationId<>@station OR RequestKey<>@key OR Marker<>@marker OR JobSequence<>@sequence OR UnitJson<>@unit))
        THROW 51000, 'Print job identity or frozen data conflict; synchronization stopped.', 1;
    UPDATE marking.StationPrintJobs SET Stage=@stage,SourceRevision=@version,UpdatedUtc=@updated,
        SentUtc=@sent,PrintedUtc=@printed,AppliedUtc=@applied,Error=@error,QrCode=@qr,ManualApplied=@manual,ReplicatedUtc=SYSUTCDATETIME()
        WHERE Id=@id AND SourceRevision<@version;
END
ELSE
BEGIN
    EXEC marking.reserve_print_qr @id,@station,@key,@unit;
    INSERT marking.StationPrintJobs(Id,StationId,RequestKey,Marker,UnitJson,JobSequence,Stage,SourceRevision,
        CreatedUtc,UpdatedUtc,SentUtc,PrintedUtc,AppliedUtc,Error,QrCode,ManualApplied,ReplicatedUtc)
    VALUES(@id,@station,@key,@marker,@unit,@sequence,@stage,@version,
        @created,@updated,@sent,@printed,@applied,@error,@qr,@manual,SYSUTCDATETIME());
END",tx);
            q.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=row.Job.Id;
            Text(q,"@station",row.StationId,64);Text(q,"@key",row.Job.RequestKey,200);
            q.Parameters.Add("@marker",SqlDbType.Int).Value=(int)row.Job.Marker;
            Text(q,"@unit",JsonSerializer.Serialize(row.Job.Unit,WireJson.Options),-1);
            q.Parameters.Add("@sequence",SqlDbType.BigInt).Value=(long)row.Job.Sequence;
            q.Parameters.Add("@stage",SqlDbType.Int).Value=(int)row.Job.Stage;
            q.Parameters.Add("@version",SqlDbType.BigInt).Value=row.Version;
            q.Parameters.Add("@created",SqlDbType.DateTime2).Value=row.Job.CreatedUtc.UtcDateTime;
            q.Parameters.Add("@updated",SqlDbType.DateTime2).Value=row.UpdatedUtc.UtcDateTime;
            Timestamp(q,"@sent",row.SentUtc);Timestamp(q,"@printed",row.PrintedUtc);Timestamp(q,"@applied",row.AppliedUtc);
            q.Parameters.Add("@error",SqlDbType.NVarChar,2000).Value=row.Error is null?DBNull.Value:row.Error[..Math.Min(row.Error.Length,2000)];
            string? qr=row.Job.Stage==JobStage.Applied&&row.Job.Unit.LabelFields?.TryGetValue("УникКод",out var value)==true?value:null;
            q.Parameters.Add("@qr",SqlDbType.NVarChar,2048).Value=string.IsNullOrEmpty(qr)?DBNull.Value:qr;
            q.Parameters.Add("@manual",SqlDbType.Bit).Value=row.ManualApplied;
            await SqlPrintQr.ExecuteAsync(q,row.Job.Unit.Number,ct);
        }
        await tx.CommitAsync(ct);
    }
    private static void Timestamp(SqlCommand q,string name,DateTimeOffset? value)=>q.Parameters.Add(name,SqlDbType.DateTime2).Value=value is null?DBNull.Value:value.Value.UtcDateTime;
}
