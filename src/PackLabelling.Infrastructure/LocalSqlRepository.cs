using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using System.Data;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

// Local SQL Server Express is authoritative for requests, sequence allocation, print jobs and their outbox.
public sealed partial class LocalSqlRepository : IProductionRepository,ILocalReplicationStore,IPrintArtifactStore,IRollRecoveryStore,IAsyncDisposable {
    private readonly string _connectionString;
    private readonly bool _printedRollExport;
    private readonly string _stationId;
    private readonly TimeSpan _maximumCacheAge;
    private readonly SemaphoreSlim _identityGate=new(1,1);
    private bool _identityVerified;
    private readonly ConcurrentDictionary<string,byte> _wantedProducts=new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<UnitReference,byte> _wantedUnits=new();
    public ReferenceDemand GetReferenceDemand()=>new(_wantedProducts.Keys.Take(32).ToArray(),_wantedUnits.Keys.Take(32).ToArray());

    public LocalSqlRepository(string connectionString,string stationId,int cacheMaxAgeHours,bool printedRollExport=false) {
        var settings=new SqlConnectionStringBuilder(connectionString) {
            ConnectTimeout=3,PersistSecurityInfo=false,ApplicationName="PackLabelling.Local",MultipleActiveResultSets=false
        };
        string host=settings.DataSource.Split('\\',',')[0];
        if(!new[]{".","(local)","localhost","127.0.0.1","::1",Environment.MachineName}.Contains(host,StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Local SQL Server must be on this PC. LocalDB and remote hosts are not supported.");
        if(string.IsNullOrWhiteSpace(settings.InitialCatalog)||new[]{"master","model","msdb","tempdb"}.Contains(settings.InitialCatalog,StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Use a dedicated local application database.");
        _connectionString=settings.ConnectionString;
        _printedRollExport=printedRollExport;
        _stationId=stationId;_maximumCacheAge=TimeSpan.FromHours(cacheMaxAgeHours);
    }

    private static SqlCommand Command(SqlConnection c,string sql,SqlTransaction? tx=null)=>new(sql,c,tx){CommandTimeout=5};
    private async Task<SqlConnection> OpenAsync(CancellationToken ct) {
        await EnsureIdentityAsync(ct);
        return await ConnectAsync(ct);
    }
    private async Task<SqlConnection> ConnectAsync(CancellationToken ct) {
        var connection=new SqlConnection(_connectionString);
        try {await connection.OpenAsync(ct);return connection;}
        catch {await connection.DisposeAsync();throw;}
    }
    private async Task EnsureIdentityAsync(CancellationToken ct) {
        if(Volatile.Read(ref _identityVerified))return;
        await _identityGate.WaitAsync(ct);
        try {
            if(_identityVerified)return;
            await using var c=await ConnectAsync(ct);
            await using var q=Command(c,@"INSERT INTO marking.station_settings(id,station_id,schema_version) SELECT 1,@station,1 WHERE NOT EXISTS(SELECT 1 FROM marking.station_settings WITH(UPDLOCK,HOLDLOCK) WHERE id=1);
SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1;");
            q.Parameters.AddWithValue("station",_stationId);
            string? stored=await q.ExecuteScalarAsync(ct) as string;
            if(stored!=_stationId)throw new InvalidOperationException("StationId differs from this local SQL Server database, or its schema version is unsupported. Do not reassign an existing station database.");
            Volatile.Write(ref _identityVerified,true);
        } finally { _identityGate.Release(); }
    }

    public async Task<ProductData> GetProductAsync(string code,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT payload,cached_utc FROM marking.product_cache WHERE code=@code");
        q.Parameters.AddWithValue("code",code);
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct)) {
            if(_wantedProducts.Count<256)_wantedProducts.TryAdd(code,0);
            throw new ReferenceDataUnavailableException("В локальном кэше нет продукта "+code+". Загрузка из MS SQL Server запрошена.");
        }
        try { RequireFresh(r.GetDateTime(1),"продукта "+code); }
        catch(ReferenceDataUnavailableException) { if(_wantedProducts.Count<256)_wantedProducts.TryAdd(code,0);throw; }
        return JsonSerializer.Deserialize<ProductData>(r.GetString(0),WireJson.Options)??throw new InvalidDataException("Invalid cached product.");
    }
    public async Task<UnitData> GetUnitAsync(UnitKind kind,string number,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT payload,cached_utc FROM marking.unit_cache WHERE kind=@kind AND unit_number=@number");
        q.Parameters.AddWithValue("kind",(int)kind);q.Parameters.AddWithValue("number",number);
        await using var r=await q.ExecuteReaderAsync(ct);
        var demand=new UnitReference(kind,number);
        if(!await r.ReadAsync(ct)) {
            if(_wantedUnits.Count<256)_wantedUnits.TryAdd(demand,0);
            throw new ReferenceDataUnavailableException("В локальном кэше нет данных изделия "+number+". Запрос удерживается до загрузки данных.");
        }
        try { RequireFresh(r.GetDateTime(1),"изделия "+number); }
        catch(ReferenceDataUnavailableException) { if(_wantedUnits.Count<256)_wantedUnits.TryAdd(demand,0);throw; }
        return JsonSerializer.Deserialize<UnitData>(r.GetString(0),WireJson.Options)??throw new InvalidDataException("Invalid cached unit.");
    }
    private void RequireFresh(DateTime cachedUtc,string description) {
        if(DateTime.UtcNow-cachedUtc>_maximumCacheAge||cachedUtc>DateTime.UtcNow.AddMinutes(5))
            throw new ReferenceDataUnavailableException("Кэш "+description+" устарел или время ПК неверно. Обновите данные из MS SQL Server.");
    }

    public async Task<RequestRecord?> ReadRequestAsync(string key,CancellationToken ct) {
        await using var connection=await OpenAsync(ct);
        await using var query=Command(connection,"SELECT stage,unit_identity FROM marking.requests WHERE request_key=@key");
        query.Parameters.AddWithValue("key",key);
        await using var reader=await query.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?ReadRequest(key,reader):null;
    }
    public async Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct,string? unitIdentity=null) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        await using(var insert=Command(c,@"IF NOT EXISTS(SELECT 1 FROM marking.requests WITH(UPDLOCK,HOLDLOCK) WHERE request_key=@key)
 INSERT INTO marking.requests(request_key,stage,updated_utc,unit_identity) VALUES (@key,0,SYSUTCDATETIME(),@unit);
ELSE IF @unit IS NOT NULL
 UPDATE marking.requests SET unit_identity=@unit WHERE request_key=@key AND stage=0 AND unit_identity IS NULL;",tx)) {
            insert.Parameters.AddWithValue("key",key);
            insert.Parameters.Add("unit",SqlDbType.NVarChar,64).Value=(object?)unitIdentity??DBNull.Value;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using var q=Command(c,"SELECT stage,unit_identity FROM marking.requests WHERE request_key=@key",tx);
        q.Parameters.AddWithValue("key",key);
        await using var reader=await q.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct))throw new InvalidDataException("Запрос линии не сохранён.");
        var request=ReadRequest(key,reader);
        await reader.DisposeAsync();await tx.CommitAsync(ct);return request;
    }
    private static RequestRecord ReadRequest(string key,SqlDataReader reader)=>
        new(key,(RequestStage)reader.GetInt32(0),reader.IsDBNull(1)?null:reader.GetString(1));
    public async Task<bool> TryStartRequestAsync(string key,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"UPDATE marking.requests SET stage=1,updated_utc=SYSUTCDATETIME() WHERE request_key=@key AND stage=0");
        q.Parameters.AddWithValue("key",key);return await q.ExecuteNonQueryAsync(ct)==1;
    }
    public async Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"UPDATE marking.requests SET stage=@stage,updated_utc=SYSUTCDATETIME() WHERE request_key=@key AND (stage<>2 OR @stage=2)");
        q.Parameters.AddWithValue("key",key);q.Parameters.AddWithValue("stage",(int)stage);
        if(await q.ExecuteNonQueryAsync(ct)==0&&stage!=RequestStage.Completed)
            throw new InvalidOperationException("Request is missing or already completed.");
    }
    public async Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        await using(var insert=Command(c,@"IF NOT EXISTS(SELECT 1 FROM marking.print_jobs WITH(UPDLOCK,HOLDLOCK) WHERE request_key=@key AND marker=@marker)
BEGIN
DECLARE @sequence bigint=NEXT VALUE FOR marking.job_sequence;
INSERT INTO marking.print_jobs(id,station_id,request_key,marker,unit_json,job_sequence,stage,created_utc,updated_utc)
VALUES(@id,@station,@key,@marker,@unit,@sequence,0,SYSUTCDATETIME(),SYSUTCDATETIME());
END;
DECLARE @queuedId uniqueidentifier,@queuedUnit nvarchar(max);
SELECT @queuedId=id,@queuedUnit=unit_json FROM marking.print_jobs WHERE request_key=@key AND marker=@marker AND stage=0;
IF @queuedId IS NOT NULL
 EXEC marking.reserve_print_qr @queuedId,@station,@key,@queuedUnit;",tx)) {
            insert.Parameters.AddWithValue("id",Guid.NewGuid());insert.Parameters.AddWithValue("station",_stationId);
            insert.Parameters.AddWithValue("key",key);insert.Parameters.AddWithValue("marker",(int)marker);
            insert.Parameters.AddWithValue("unit",JsonSerializer.Serialize(unit,WireJson.Options));
            await SqlPrintQr.ExecuteAsync(insert,unit.Number,ct);
        }
        await using var q=Command(c,"SELECT id,unit_json,job_sequence,stage,created_utc FROM marking.print_jobs WHERE request_key=@key AND marker=@marker",tx);
        q.Parameters.AddWithValue("key",key);q.Parameters.AddWithValue("marker",(int)marker);
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))throw new InvalidDataException("Local print job insert failed.");
        var job=new PrintJob(r.GetGuid(0),key,marker,JsonSerializer.Deserialize<UnitData>(r.GetString(1),WireJson.Options)!,checked((uint)r.GetInt64(2)),(JobStage)r.GetInt32(3),Utc(r.GetDateTime(4)));
        await r.DisposeAsync();await tx.CommitAsync(ct);return job;
    }
    public async Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        string? qr=null,lineRequest=null;
        if(stage==JobStage.Applied) {
            await using var read=Command(c,"SELECT unit_json FROM marking.print_jobs WHERE id=@id");
            read.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
            string? frozen=await read.ExecuteScalarAsync(ct) as string;
            if(frozen is not null) {
                var unit=JsonSerializer.Deserialize<UnitData>(frozen,WireJson.Options)
                    ??throw new InvalidDataException("Нет сохранённых данных для QR.");
                qr=unit.LabelFields?.GetValueOrDefault("УникКод");
                lineRequest=unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey);
            }
        }
        await using var q=Command(c,@"SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE marking.print_jobs SET
 stage=CASE WHEN stage=6 AND @stage IN(1,2,5) THEN stage ELSE @stage END,
 error=CASE WHEN stage=6 AND @stage IN(1,2,5) THEN error ELSE @error END,
 updated_utc=SYSUTCDATETIME(),revision=revision+1,
sent_utc=CASE WHEN @stage=2 AND sent_utc IS NULL THEN SYSUTCDATETIME() ELSE sent_utc END,
printed_utc=CASE WHEN @stage=3 AND printed_utc IS NULL THEN SYSUTCDATETIME() ELSE printed_utc END,
applied_utc=CASE WHEN @stage=4 AND applied_utc IS NULL THEN SYSUTCDATETIME() ELSE applied_utc END,
qr_code=CASE WHEN @stage=4 THEN NULLIF(@qr,N'') ELSE qr_code END
WHERE id=@id AND (stage<>4 OR @stage=4);
IF @stage=4 UPDATE marking.requests SET stage=2,updated_utc=SYSUTCDATETIME()
WHERE request_key=COALESCE(@lineRequest,(SELECT COALESCE(r.request_key,p.request_key) FROM marking.print_jobs p LEFT JOIN marking.print_jobs r ON r.id=p.retry_root WHERE p.id=@id));
COMMIT;");
        q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("stage",(int)stage);
        q.Parameters.Add("@qr",SqlDbType.NVarChar,2048).Value=(object?)qr??DBNull.Value;
        q.Parameters.Add("@lineRequest",SqlDbType.NVarChar,200).Value=(object?)lineRequest??DBNull.Value;
        q.Parameters.Add("error",SqlDbType.NVarChar,2000).Value=error is null?DBNull.Value:error[..Math.Min(error.Length,2000)];
        if(await q.ExecuteNonQueryAsync(ct)==0&&stage!=JobStage.Applied)
            throw new InvalidOperationException("Print job is missing or already applied.");
    }
    public async Task<uint> AllocateWinderCycleAsync(string offerKey,string unitIdentity,CancellationToken ct,uint expected=0) {
        await using var connection=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using var command=Command(connection,@"IF @expected=0 AND NOT EXISTS(SELECT 1 FROM marking.winder_offers WITH(UPDLOCK,HOLDLOCK) WHERE offer_key=@key)
 INSERT marking.winder_offers(offer_key,unit_identity,cycle_number) VALUES(@key,@unit,NEXT VALUE FOR marking.job_sequence);
SELECT cycle_number FROM marking.winder_offers WHERE offer_key=@key AND unit_identity=@unit
 AND (@expected=0 OR cycle_number=@expected);",tx);
        command.Parameters.Add("@key",SqlDbType.NVarChar,250).Value=offerKey;
        command.Parameters.Add("@unit",SqlDbType.NVarChar,129).Value=unitIdentity;
        command.Parameters.Add("@expected",SqlDbType.BigInt).Value=(long)expected;
        if(await command.ExecuteScalarAsync(ct) is not long sequence)
            throw new InvalidOperationException("Номер цикла намотчика не подтверждён локальной базой.");
        await tx.CommitAsync(ct);
        return checked((uint)sequence);
    }
    public async Task<uint> NextSequenceAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT NEXT VALUE FOR marking.job_sequence");
        return checked((uint)Convert.ToInt64(await q.ExecuteScalarAsync(ct)));
    }
    public async Task RecoverAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        await using var q=Command(c,@"UPDATE marking.print_jobs SET stage=6,error='Interrupted service session; check physical result',updated_utc=SYSUTCDATETIME(),revision=revision+1 WHERE stage IN(1,2,3) OR (stage=0 AND retry_root IS NOT NULL);
UPDATE r SET stage=CASE WHEN r.unit_identity IS NOT NULL AND NOT EXISTS (
 SELECT 1 FROM marking.print_jobs p WHERE p.marker=0 AND p.stage=6 AND
 (p.printed_utc IS NOT NULL OR JSON_VALUE(p.unit_json,N'$.labelFields.__packlabelling_apply_cycle')=N'1') AND
 (p.request_key=r.request_key OR JSON_VALUE(p.unit_json,N'$.labelFields.__packlabelling_line_request') COLLATE Latin1_General_100_BIN2=r.request_key)
) THEN 3 ELSE 4 END,updated_utc=SYSUTCDATETIME()
FROM marking.requests r WHERE r.stage=1;",tx);
        await q.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
    public async Task<bool> PingAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        string? error=await SqlConnectionDiagnostics.ReadLocalSchemaErrorAsync(c,ct);
        if(error is not null)throw new InvalidDataException(error);
        return true;
    }
    private const string RecoveryEvidence=@"(p.printed_utc IS NOT NULL OR r.printed_utc IS NOT NULL OR
JSON_VALUE(p.unit_json,N'$.labelFields.__packlabelling_apply_cycle')=N'1')";
    private const string LatestUnresolvedAttempt=@"NOT EXISTS(SELECT 1 FROM marking.print_jobs x
WHERE COALESCE(x.retry_root,x.id)=COALESCE(p.retry_root,p.id) AND (x.stage=4 OR x.job_sequence>p.job_sequence))";

    public async Task<RollRecoveryView[]> ReadRollRecoveriesAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,$@"SELECT TOP(20) p.id,p.unit_json,p.error,
COALESCE(p.printed_utc,r.printed_utc,p.sent_utc,r.sent_utc,p.updated_utc),p.marker,p.application_attempt,
COALESCE(r.request_key,p.request_key)
FROM marking.print_jobs p LEFT JOIN marking.print_jobs r ON r.id=p.retry_root
WHERE p.stage=6 AND p.applied_utc IS NULL AND {RecoveryEvidence} AND {LatestUnresolvedAttempt}
ORDER BY p.created_utc,p.id");
        await using var reader=await q.ExecuteReaderAsync(ct);
        var rows=new List<RollRecoveryView>();
        while(await reader.ReadAsync(ct)) {
            var unit=JsonSerializer.Deserialize<UnitData>(reader.GetString(1),WireJson.Options)
                ??throw new InvalidDataException("Повреждены данные рулонной этикетки.");
            string? qr=unit.LabelFields?.GetValueOrDefault("УникКод");
            rows.Add(new(reader.GetGuid(0),unit.Number,unit.Product.Code,qr,
                reader.IsDBNull(2)?null:reader.GetString(2),Utc(reader.GetDateTime(3)),(MarkerId)reader.GetInt32(4),reader.GetInt32(5),
                ManualArticles.RecoveryLineRequest(unit,reader.GetString(6))));
        }
        return rows.ToArray();
    }

    public async Task ConfirmManualRollAppliedAsync(Guid jobId,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        string requestKey;
        UnitData unit;
        DateTime? printTime;
        await using(var query=Command(c,$@"SELECT COALESCE(r.request_key,p.request_key),p.unit_json,
COALESCE(p.printed_utc,r.printed_utc,p.sent_utc,r.sent_utc)
FROM marking.print_jobs p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN marking.print_jobs r ON r.id=p.retry_root
WHERE p.id=@id AND p.stage=6 AND p.applied_utc IS NULL AND {RecoveryEvidence} AND {LatestUnresolvedAttempt}",tx)) {
            query.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=jobId;
            await using var reader=await query.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))throw new InvalidOperationException("Рулонное задание не ожидает подтверждения ручного наклеивания.");
            requestKey=reader.GetString(0);
            unit=JsonSerializer.Deserialize<UnitData>(reader.GetString(1),WireJson.Options)
                ??throw new InvalidDataException("Повреждены сохранённые данные этикетки.");
            printTime=reader.IsDBNull(2)?null:reader.GetDateTime(2);
        }
        string? qr=unit.LabelFields?.GetValueOrDefault("УникКод");
        bool enabled=unit.LabelFields?.TryGetValue("QREnabled",out var flag)==true &&
            (flag=="1" || string.Equals(flag,"true",StringComparison.OrdinalIgnoreCase));
        if(enabled&&string.IsNullOrWhiteSpace(qr))throw new InvalidOperationException("QR отсутствует в напечатанном задании; подтверждение запрещено.");
        await using(var update=Command(c,@"UPDATE marking.print_jobs SET
 stage=4,applied_utc=SYSUTCDATETIME(),updated_utc=SYSUTCDATETIME(),revision=revision+1,
 qr_code=@qr,manual_applied=1,error=NULL,printed_utc=COALESCE(printed_utc,@printed,SYSUTCDATETIME())
 WHERE id=@id AND stage=6 AND applied_utc IS NULL",tx)) {
            update.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=jobId;
            update.Parameters.Add("@printed",SqlDbType.DateTime2).Value=(object?)printTime??DBNull.Value;
            update.Parameters.Add("@qr",SqlDbType.NVarChar,2048).Value=string.IsNullOrWhiteSpace(qr)?DBNull.Value:qr;
            if(await update.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Состояние рулонного задания изменилось.");
        }
        string? heldRequest=unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey);
        await using(var req=Command(c,@"UPDATE marking.requests SET stage=2,updated_utc=SYSUTCDATETIME()
WHERE request_key=@key AND stage IN(1,3,4)",tx)) {
            req.Parameters.Add("@key",SqlDbType.NVarChar,200).Value=heldRequest??requestKey;
            await req.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }
    public async Task DiscardUnappliedRollAsync(Guid jobId,CancellationToken ct) {
        await using var connection=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await using var discard=Command(connection,$@"UPDATE p
SET stage=5,error=N'Оператор повторил цикл для другого рулона.',updated_utc=SYSUTCDATETIME(),revision=revision+1
OUTPUT COALESCE(JSON_VALUE(inserted.unit_json,N'$.labelFields.__packlabelling_line_request') COLLATE Latin1_General_100_BIN2,
    r.request_key,inserted.request_key)
FROM marking.print_jobs p LEFT JOIN marking.print_jobs r ON r.id=p.retry_root
WHERE p.id=@id AND p.marker=0 AND p.stage=6 AND p.applied_utc IS NULL AND {RecoveryEvidence} AND {LatestUnresolvedAttempt}",tx);
        discard.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=jobId;
        if(await discard.ExecuteScalarAsync(ct) is not string key)
            throw new InvalidOperationException("Запрос восстановления устарел.");
        await using var request=Command(connection,@"UPDATE marking.requests SET stage=3,updated_utc=SYSUTCDATETIME()
WHERE request_key=@key AND stage IN(1,4)",tx);
        request.Parameters.Add("@key",SqlDbType.NVarChar,200).Value=key;
        await request.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct)=>(await ReadHistoryAsync(null,0,100,ct)).Rows;

    public Task<(PrintHistoryRow[] Rows,long RollCount)> ListBatchProductsAsync(long id,int offset,int pageSize,CancellationToken ct) {
        if(id<=0||offset<0||pageSize is <1 or >200)throw new ArgumentOutOfRangeException(nameof(pageSize));
        return ReadHistoryAsync(id,offset,pageSize+1,ct);
    }

    private async Task<(PrintHistoryRow[] Rows,long RollCount)> ReadHistoryAsync(long? batchId,int offset,int limit,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        string syncStatus=_printedRollExport
            ?"CASE WHEN "+ExportablePrintedRoll+" THEN CASE WHEN "+PrintedRollAcknowledged+" THEN 1 ELSE 0 END END"
            :"CASE WHEN synced_revision>=revision THEN 1 ELSE 0 END";
        string batchFilter=batchId is null?"":"""
             AND EXISTS (SELECT 1 FROM marking.batches b WHERE b.id=@batch
               AND (b.batch_number IS NULL OR TRY_CONVERT(int,JSON_VALUE(p.unit_json,'$.product.batch'))=b.batch_number)
               AND (b.batch_date IS NULL OR TRY_CONVERT(date,JSON_VALUE(p.unit_json,'$.product.batchDate'),23)=b.batch_date)
               AND (
                 LTRIM(RTRIM(JSON_VALUE(p.unit_json,'$.labelFields.ProductEKN'))) COLLATE Latin1_General_100_BIN2 IN
                   (b.product_ekn,b.product_code,JSON_VALUE(b.confirmation,'$.product.code'))
                 OR JSON_VALUE(p.unit_json,'$.product.code') COLLATE Latin1_General_100_BIN2 IN
                   (b.product_ekn,b.product_code,JSON_VALUE(b.confirmation,'$.product.code'))))
            """;
        string selection=" FROM marking.print_jobs p WHERE "+AppliedJob+" "+batchFilter;
        string count=batchId is null?"":"; SELECT COUNT_BIG(*)"+selection+" AND marker=0";
        await using var q=Command(c,"SELECT id,created_utc,marker,JSON_VALUE(unit_json,'$.number'),stage,CAST("+syncStatus+
            " AS bit),"+StoredQr+selection+
            " ORDER BY created_utc DESC,id DESC OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY"+count);
        q.Parameters.Add("@offset",SqlDbType.Int).Value=offset;
        q.Parameters.Add("@limit",SqlDbType.Int).Value=limit;
        if(batchId is {} id)q.Parameters.Add("@batch",SqlDbType.BigInt).Value=id;
        await using var r=await q.ExecuteReaderAsync(ct);var rows=new List<PrintHistoryRow>();
        while(await r.ReadAsync(ct))rows.Add(new(r.GetGuid(0),Utc(r.GetDateTime(1)),(MarkerId)r.GetInt32(2),r.GetString(3),
            (JobStage)r.GetInt32(4),r.IsDBNull(5)?null:r.GetBoolean(5),r.IsDBNull(6)?null:r.GetString(6)));
        long rollCount=await r.NextResultAsync(ct)&&await r.ReadAsync(ct)?r.GetInt64(0):0;
        return (rows.ToArray(),rollCount);
    }

    public async Task CacheAsync(ReferenceBatch batch,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        foreach(var product in batch.Products) {
            await using var q=Command(c,@"IF EXISTS(SELECT 1 FROM marking.product_cache WITH(UPDLOCK,HOLDLOCK) WHERE code=@code)
UPDATE marking.product_cache SET payload=@payload,cached_utc=@utc WHERE code=@code AND cached_utc<=@utc;
ELSE INSERT marking.product_cache(code,payload,cached_utc) VALUES(@code,@payload,@utc);",tx);
            q.Parameters.AddWithValue("code",product.Code);q.Parameters.AddWithValue("payload",JsonSerializer.Serialize(product,WireJson.Options));q.Parameters.Add("utc",SqlDbType.DateTime2).Value=batch.FetchedUtc.UtcDateTime;
            await q.ExecuteNonQueryAsync(ct);
        }
        foreach(var unit in batch.Units) {
            await using var q=Command(c,@"IF EXISTS(SELECT 1 FROM marking.unit_cache WITH(UPDLOCK,HOLDLOCK) WHERE kind=@kind AND unit_number=@number)
UPDATE marking.unit_cache SET payload=@payload,cached_utc=@utc WHERE kind=@kind AND unit_number=@number AND cached_utc<=@utc;
ELSE INSERT marking.unit_cache(kind,unit_number,payload,cached_utc) VALUES(@kind,@number,@payload,@utc);",tx);
            q.Parameters.AddWithValue("kind",(int)unit.Kind);q.Parameters.AddWithValue("number",unit.Number);q.Parameters.AddWithValue("payload",JsonSerializer.Serialize(unit,WireJson.Options));q.Parameters.Add("utc",SqlDbType.DateTime2).Value=batch.FetchedUtc.UtcDateTime;
            await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        foreach(var product in batch.Products)_wantedProducts.TryRemove(product.Code,out _);
        foreach(var unit in batch.Units)_wantedUnits.TryRemove(new(unit.Kind,unit.Number),out _);
    }
    public async Task<ReplicatedPrintJob[]> ReadPendingAsync(int limit,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT TOP(@limit) "+ReplicationColumns+
            " FROM marking.print_jobs WHERE synced_revision<revision ORDER BY updated_utc,id");
        q.Parameters.AddWithValue("limit",limit);
        return await ReadReplicationRowsAsync(q,ct);
    }
    private static async Task<ReplicatedPrintJob[]> ReadReplicationRowsAsync(SqlCommand q,CancellationToken ct) {
        await using var r=await q.ExecuteReaderAsync(ct);var rows=new List<ReplicatedPrintJob>();
        while(await r.ReadAsync(ct)) {
            var job=new PrintJob(r.GetGuid(0),r.GetString(1),(MarkerId)r.GetInt32(2),JsonSerializer.Deserialize<UnitData>(r.GetString(3),WireJson.Options)!,checked((uint)r.GetInt64(4)),(JobStage)r.GetInt32(5),Utc(r.GetDateTime(6)));
            rows.Add(new(job,r.GetString(7),r.GetInt64(8),Utc(r.GetDateTime(9)),NullableUtc(r,10),NullableUtc(r,11),NullableUtc(r,12),
                r.IsDBNull(13)?null:r.GetString(13),r.GetBoolean(14),r.IsDBNull(15)?null:r.GetString(15)));
        }
        return rows.ToArray();
    }
    public async Task AcknowledgeAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=(SqlTransaction)await c.BeginTransactionAsync(ct);
        foreach(var row in records) {
            await using var q=Command(c,$@"UPDATE marking.print_jobs SET
 synced_revision=CASE WHEN synced_revision>@version THEN synced_revision ELSE @version END,
 sent=CASE WHEN revision=@version AND stage=4 AND {StoredQr} IS NOT NULL THEN CAST(1 AS bit) ELSE sent END
 WHERE id=@id AND revision>=@version AND station_id=@station",tx);
            q.Parameters.AddWithValue("id",row.Job.Id);q.Parameters.AddWithValue("version",row.Version);q.Parameters.AddWithValue("station",row.StationId);
            if(await q.ExecuteNonQueryAsync(ct)!=1)throw new InvalidOperationException("Local synchronization acknowledgement no longer matches the job.");
        }
        await tx.CommitAsync(ct);
    }
    public async Task<long> PendingCountAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT COUNT(*) FROM marking.print_jobs WHERE synced_revision<revision");
        return Convert.ToInt64(await q.ExecuteScalarAsync(ct));
    }
    private static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
    private static DateTimeOffset? NullableUtc(SqlDataReader r,int column)=>r.IsDBNull(column)?null:Utc(r.GetDateTime(column));
    public ValueTask DisposeAsync() { _identityGate.Dispose();return ValueTask.CompletedTask; }
}
