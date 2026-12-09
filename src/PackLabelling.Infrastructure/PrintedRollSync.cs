using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class PrintedRollSync(LocalSqlRepository local,ErpArticleSource erp,EquipmentOptions options,RuntimeState state)
    : BackgroundService {
    private readonly PrintedRollStore _remote=new(options.ConnectionString,options.PrintedRollsTable);
    private readonly SemaphoreSlim _sync=new(1,1);
    private Guid? _after;
    private DateTimeOffset? _lastSync;

    public static async Task CheckTargetAsync(EquipmentOptions options,CancellationToken ct) {
        var remote=new PrintedRollStore(options.ConnectionString,options.PrintedRollsTable);
        await using var connection=await remote.OpenAsync(ct);
        await remote.CheckAccessAsync(connection,ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                bool? erpConnected=null;
                string? error=null;
                if(options.ErpArticles.Enabled) {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(options.RemoteOperationTimeoutMs);
                    try {await erp.CheckAccessAsync(deadline.Token);erpConnected=true;}
                    catch(Exception ex) when(!ct.IsCancellationRequested) {
                        erpConnected=false;
                        error="1С: "+ErrorText(ex);
                    }
                }
                bool exportConnected=false;
                long pending=0;
                DateTimeOffset started=state.Clock.GetUtcNow();
                int added=0,existing=0,conflicts=0;
                string? exportError=null;
                try {
                    pending=await local.CountPendingPrintedRollsAsync(ct);
                    await _sync.WaitAsync(ct);
                    try {
                        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        deadline.CancelAfter(options.RemoteOperationTimeoutMs);
                        var token=deadline.Token;
                        var rows=await local.ReadPendingPrintedRollsAsync(options.SyncBatchSize,_after,token);
                        await using var connection=await _remote.OpenAsync(token);
                        await _remote.CheckAccessAsync(connection,token);
                        var accepted=new List<ReplicatedPrintJob>();
                        foreach(var row in rows) {
                            var label=PrintedRollLabel.From(row);
                            if(label is null)continue;
                            switch(await _remote.WriteAsync(connection,label,token)) {
                                case PrintedRollWrite.Added: added++;break;
                                case PrintedRollWrite.Existing: existing++;break;
                                case PrintedRollWrite.Conflict: conflicts++;continue;
                            }
                            accepted.Add(row);
                        }
                        if(accepted.Count>0) {
                            await local.AcknowledgeAsync(accepted,ct);
                            _lastSync=DateTimeOffset.UtcNow;
                            pending=await local.CountPendingPrintedRollsAsync(ct);
                        }
                        _after=rows.Length==options.SyncBatchSize?rows[^1].Job.Id:null;
                        exportConnected=true;
                        if(conflicts>0)error=Append(error,$"Конфликт QR: {conflicts}.");
                    } finally {_sync.Release();}
                } catch(Exception ex) when(!ct.IsCancellationRequested) {
                    exportError=ErrorText(ex);
                    error=Append(error,"Запись этикеток: "+exportError);
                }
                if(!ct.IsCancellationRequested)
                    state.SetSynchronization(exportConnected,pending,_lastSync,error,erpConnected,
                        new(started,added,existing,conflicts,exportError));
                await Task.Delay(options.SyncPollMs,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }

    public async Task<PrintedRollReconciliation> ReconcileAsync(PrintedRollBatch batch,CancellationToken ct) {
        ArticleProductionRepository.RequireStoredEkn(batch.Ekn);
        if(batch.Number<1||batch.Date==DateOnly.MinValue)throw new ArgumentException("Выберите номер и дату партии.");
        await _sync.WaitAsync(ct);
        try {
            var rows=await local.ReadPrintedRollBatchAsync(batch,ct);
            await using var connection=await _remote.OpenAsync(ct);
            var remote=await _remote.ReadBatchAsync(connection,batch,ct);
            var candidates=new HashSet<string>(StringComparer.Ordinal);
            var confirmed=new List<ReplicatedPrintJob>();
            int withoutQr=0,already=0,missing=0,conflicts=0;
            foreach(var row in rows) {
                var label=PrintedRollLabel.From(row);
                if(label is null){withoutQr++;continue;}
                candidates.Add(label.Qr);
                switch(await _remote.WriteAsync(connection,label,ct)) {
                    case PrintedRollWrite.Added:missing++;break;
                    case PrintedRollWrite.Existing:already++;break;
                    case PrintedRollWrite.Conflict:conflicts++;continue;
                }
                confirmed.Add(row);
            }
            if(confirmed.Count>0) {
                await local.AcknowledgeAsync(confirmed,ct);
                _lastSync=DateTimeOffset.UtcNow;
            }
            int remoteOnly=remote.Distinct(StringComparer.Ordinal).Count(qr=>!candidates.Contains(qr));
            return new(rows.Length,withoutQr,already,missing,remoteOnly,conflicts);
        } finally {_sync.Release();}
    }

    private static string Append(string? first,string message)=>first is null?message:first+" · "+message;
    private static string ErrorText(Exception error)=>error is OperationCanceledException?"Истекло время ожидания.":error.Message;
}
