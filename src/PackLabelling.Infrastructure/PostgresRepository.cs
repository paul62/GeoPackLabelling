using System.Text.Json;
using System.Collections.Concurrent;
using Npgsql;
using NpgsqlTypes;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

// PostgreSQL is authoritative for requests, sequence allocation, print jobs and their outbox.
public sealed partial class PostgresRepository : IProductionRepository,ILocalReplicationStore,IPrintArtifactStore,IAsyncDisposable {
    private readonly NpgsqlDataSource _source;
    private readonly string _stationId;
    private readonly TimeSpan _maximumCacheAge;
    private readonly SemaphoreSlim _identityGate=new(1,1);
    private bool _identityVerified;
    private readonly ConcurrentDictionary<string,byte> _wantedProducts=new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<UnitReference,byte> _wantedUnits=new();
    public ReferenceDemand GetReferenceDemand()=>new(_wantedProducts.Keys.Take(32).ToArray(),_wantedUnits.Keys.Take(32).ToArray());

    public PostgresRepository(string connectionString,string stationId,int cacheMaxAgeHours) {
        var settings=new NpgsqlConnectionStringBuilder(connectionString) {
            Timeout=3,CommandTimeout=5,IncludeErrorDetail=false,Options="-c synchronous_commit=on"
        };
        if(settings.Host is not ("localhost" or "127.0.0.1" or "::1"))
            throw new ArgumentException("PostgreSQL must be local: configure localhost, 127.0.0.1 or ::1.");
        _source=NpgsqlDataSource.Create(settings.ConnectionString);
        _stationId=stationId;_maximumCacheAge=TimeSpan.FromHours(cacheMaxAgeHours);
    }

    private static NpgsqlCommand Command(NpgsqlConnection c,string sql,NpgsqlTransaction? tx=null)=>new(sql,c,tx){CommandTimeout=5};
    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct) {
        await EnsureIdentityAsync(ct);
        return await _source.OpenConnectionAsync(ct);
    }
    private async Task EnsureIdentityAsync(CancellationToken ct) {
        if(Volatile.Read(ref _identityVerified))return;
        await _identityGate.WaitAsync(ct);
        try {
            if(_identityVerified)return;
            await using var c=await _source.OpenConnectionAsync(ct);
            await using var q=Command(c,@"INSERT INTO marking.station_settings(id,station_id,schema_version) VALUES(1,@station,1) ON CONFLICT(id) DO NOTHING;
SELECT station_id FROM marking.station_settings WHERE id=1 AND schema_version=1;");
            q.Parameters.AddWithValue("station",_stationId);
            string? stored=await q.ExecuteScalarAsync(ct) as string;
            if(stored!=_stationId)throw new InvalidOperationException("StationId differs from this PostgreSQL database, or its schema version is unsupported. Do not reassign an existing station database.");
            Volatile.Write(ref _identityVerified,true);
        } finally { _identityGate.Release(); }
    }

    public async Task<ProductData> GetProductAsync(string code,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT payload::text,cached_utc FROM marking.product_cache WHERE code=@code");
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
        await using var q=Command(c,"SELECT payload::text,cached_utc FROM marking.unit_cache WHERE kind=@kind AND unit_number=@number");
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

    public async Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(ct);
        await using(var insert=Command(c,"INSERT INTO marking.requests(request_key,stage,updated_utc) VALUES(@key,0,clock_timestamp()) ON CONFLICT(request_key) DO NOTHING",tx)) {
            insert.Parameters.AddWithValue("key",key);await insert.ExecuteNonQueryAsync(ct);
        }
        await using var q=Command(c,"SELECT stage FROM marking.requests WHERE request_key=@key",tx);
        q.Parameters.AddWithValue("key",key);
        var stage=(RequestStage)Convert.ToInt32(await q.ExecuteScalarAsync(ct));
        await tx.CommitAsync(ct);return new(key,stage);
    }
    public async Task<bool> TryStartRequestAsync(string key,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"UPDATE marking.requests SET stage=1,updated_utc=clock_timestamp() WHERE request_key=@key AND stage=0");
        q.Parameters.AddWithValue("key",key);return await q.ExecuteNonQueryAsync(ct)==1;
    }
    public async Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"UPDATE marking.requests SET stage=@stage,updated_utc=clock_timestamp() WHERE request_key=@key AND (stage<>2 OR @stage=2)");
        q.Parameters.AddWithValue("key",key);q.Parameters.AddWithValue("stage",(int)stage);
        if(await q.ExecuteNonQueryAsync(ct)==0&&stage!=RequestStage.Completed)
            throw new InvalidOperationException("Request is missing or already completed.");
    }
    public async Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(ct);
        await using(var insert=Command(c,@"INSERT INTO marking.print_jobs(id,station_id,request_key,marker,unit_json,job_sequence,stage,created_utc,updated_utc)
VALUES(@id,@station,@key,@marker,CAST(@unit AS jsonb),nextval('marking.job_sequence'),0,clock_timestamp(),clock_timestamp())
ON CONFLICT(request_key,marker) DO NOTHING",tx)) {
            insert.Parameters.AddWithValue("id",Guid.NewGuid());insert.Parameters.AddWithValue("station",_stationId);
            insert.Parameters.AddWithValue("key",key);insert.Parameters.AddWithValue("marker",(int)marker);
            insert.Parameters.AddWithValue("unit",JsonSerializer.Serialize(unit,WireJson.Options));
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using var q=Command(c,"SELECT id,unit_json::text,job_sequence,stage,created_utc FROM marking.print_jobs WHERE request_key=@key AND marker=@marker",tx);
        q.Parameters.AddWithValue("key",key);q.Parameters.AddWithValue("marker",(int)marker);
        await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))throw new InvalidDataException("Local print job insert failed.");
        var job=new PrintJob(r.GetGuid(0),key,marker,JsonSerializer.Deserialize<UnitData>(r.GetString(1),WireJson.Options)!,checked((uint)r.GetInt64(2)),(JobStage)r.GetInt32(3),Utc(r.GetDateTime(4)));
        await r.DisposeAsync();await tx.CommitAsync(ct);return job;
    }
    public async Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,@"UPDATE marking.print_jobs SET stage=@stage,error=@error,updated_utc=clock_timestamp(),revision=revision+1,
sent_utc=CASE WHEN @stage=2 AND sent_utc IS NULL THEN clock_timestamp() ELSE sent_utc END,
printed_utc=CASE WHEN @stage=3 AND printed_utc IS NULL THEN clock_timestamp() ELSE printed_utc END,
applied_utc=CASE WHEN @stage=4 AND applied_utc IS NULL THEN clock_timestamp() ELSE applied_utc END
WHERE id=@id AND (stage<>4 OR @stage=4)");
        q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("stage",(int)stage);
        q.Parameters.Add("error",NpgsqlDbType.Text).Value=error is null?DBNull.Value:error[..Math.Min(error.Length,2000)];
        if(await q.ExecuteNonQueryAsync(ct)==0&&stage!=JobStage.Applied)
            throw new InvalidOperationException("Print job is missing or already applied.");
    }
    public async Task<uint> NextSequenceAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT nextval('marking.job_sequence')");
        return checked((uint)Convert.ToInt64(await q.ExecuteScalarAsync(ct)));
    }
    public async Task RecoverAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(ct);
        await using var q=Command(c,@"UPDATE marking.print_jobs SET stage=6,error='Interrupted service session; check physical result',updated_utc=clock_timestamp(),revision=revision+1 WHERE stage IN(1,2,3);
UPDATE marking.requests SET stage=4,updated_utc=clock_timestamp() WHERE stage=1;",tx);
        await q.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
    public async Task<bool> PingAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,@"SELECT to_regclass('marking.print_jobs') IS NOT NULL AND to_regclass('marking.requests') IS NOT NULL
AND to_regclass('marking.product_cache') IS NOT NULL AND to_regclass('marking.unit_cache') IS NOT NULL
AND to_regclass('marking.print_artifacts') IS NOT NULL
AND current_setting('fsync')='on' AND current_setting('full_page_writes')='on' AND current_setting('synchronous_commit')='on'");
        return await q.ExecuteScalarAsync(ct) is true;
    }
    public async Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,"SELECT id,created_utc,marker,unit_json->>'number',stage,synced_revision>=revision FROM marking.print_jobs ORDER BY created_utc DESC LIMIT 100");
        await using var r=await q.ExecuteReaderAsync(ct);var rows=new List<PrintHistoryRow>();
        while(await r.ReadAsync(ct))rows.Add(new(r.GetGuid(0),Utc(r.GetDateTime(1)),(MarkerId)r.GetInt32(2),r.GetString(3),(JobStage)r.GetInt32(4),r.GetBoolean(5)));
        return rows.ToArray();
    }

    public async Task CacheAsync(ReferenceBatch batch,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(ct);
        await using(var q=Command(c,@"INSERT INTO marking.product_cache(code,payload,cached_utc)
SELECT item->>'code',item,@utc FROM jsonb_array_elements(CAST(@payload AS jsonb)) AS item
ON CONFLICT(code) DO UPDATE SET payload=excluded.payload,cached_utc=excluded.cached_utc WHERE marking.product_cache.cached_utc<=excluded.cached_utc",tx)) {
            q.Parameters.AddWithValue("payload",JsonSerializer.Serialize(batch.Products,WireJson.Options));q.Parameters.AddWithValue("utc",batch.FetchedUtc);
            await q.ExecuteNonQueryAsync(ct);
        }
        await using(var q=Command(c,@"INSERT INTO marking.unit_cache(kind,unit_number,payload,cached_utc)
SELECT CASE item->>'kind' WHEN 'Roll' THEN 0 WHEN 'Pallet' THEN 1 END,item->>'number',item,@utc
FROM jsonb_array_elements(CAST(@payload AS jsonb)) AS item
ON CONFLICT(kind,unit_number) DO UPDATE SET payload=excluded.payload,cached_utc=excluded.cached_utc WHERE marking.unit_cache.cached_utc<=excluded.cached_utc",tx)) {
            q.Parameters.AddWithValue("payload",JsonSerializer.Serialize(batch.Units,WireJson.Options));q.Parameters.AddWithValue("utc",batch.FetchedUtc);
            await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        foreach(var product in batch.Products)_wantedProducts.TryRemove(product.Code,out _);
        foreach(var unit in batch.Units)_wantedUnits.TryRemove(new(unit.Kind,unit.Number),out _);
    }
    public async Task<ReplicatedPrintJob[]> ReadPendingAsync(int limit,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var q=Command(c,@"SELECT id,request_key,marker,unit_json::text,job_sequence,stage,created_utc,station_id,revision,updated_utc,sent_utc,printed_utc,applied_utc,error
FROM marking.print_jobs WHERE synced_revision<revision ORDER BY updated_utc,id LIMIT @limit");
        q.Parameters.AddWithValue("limit",limit);
        await using var r=await q.ExecuteReaderAsync(ct);var rows=new List<ReplicatedPrintJob>();
        while(await r.ReadAsync(ct)) {
            var job=new PrintJob(r.GetGuid(0),r.GetString(1),(MarkerId)r.GetInt32(2),JsonSerializer.Deserialize<UnitData>(r.GetString(3),WireJson.Options)!,checked((uint)r.GetInt64(4)),(JobStage)r.GetInt32(5),Utc(r.GetDateTime(6)));
            rows.Add(new(job,r.GetString(7),r.GetInt64(8),Utc(r.GetDateTime(9)),NullableUtc(r,10),NullableUtc(r,11),NullableUtc(r,12),r.IsDBNull(13)?null:r.GetString(13)));
        }
        return rows.ToArray();
    }
    public async Task AcknowledgeAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct) {
        await using var c=await OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(ct);
        foreach(var row in records) {
            await using var q=Command(c,"UPDATE marking.print_jobs SET synced_revision=GREATEST(synced_revision,@version) WHERE id=@id AND revision>=@version AND station_id=@station",tx);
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
    private static DateTimeOffset? NullableUtc(NpgsqlDataReader r,int column)=>r.IsDBNull(column)?null:Utc(r.GetDateTime(column));
    public async ValueTask DisposeAsync() { await _source.DisposeAsync();_identityGate.Dispose(); }
}
