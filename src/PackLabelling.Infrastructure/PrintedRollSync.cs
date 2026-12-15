using Microsoft.Extensions.Hosting;
using Microsoft.Data.SqlClient;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class PrintedRollSync(LocalSqlRepository local,ErpArticleSource erp,EquipmentOptions options,RuntimeState state)
    : BackgroundService {
    private readonly PrintedRollStore _remote=new(options.ConnectionString,options.PrintedRollsTable);
    private readonly TimeZoneInfo _productionZone=options.BatchPolicy.Zone();
    private readonly SemaphoreSlim _sync=new(1,1);
    private Guid? _after;
    private Guid? _auditAfter;
    private DateTimeOffset _nextAudit;
    private DateTimeOffset? _lastSync;
    private PrintSyncAttempt? _lastAttempt;
    private long _pending;
    private bool? _erpConnected;
    private string? _erpError;

    public static async Task CheckTargetAsync(EquipmentOptions options,CancellationToken ct) {
        var remote=new PrintedRollStore(options.ConnectionString,options.PrintedRollsTable);
        await using var connection=await remote.OpenAsync(ct);
        await remote.CheckAccessAsync(connection,ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                bool? erpConnected=null;
                string? erpError=null;
                if(options.ErpArticles.Enabled) {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(options.RemoteOperationTimeoutMs);
                    try {await erp.CheckAccessAsync(deadline.Token);erpConnected=true;}
                    catch(Exception ex) when(!ct.IsCancellationRequested) {
                        erpConnected=false;
                        erpError="1С: "+ErrorText(ex);
                    }
                }
                await _sync.WaitAsync(ct);
                try {
                    _erpConnected=erpConnected;
                    _erpError=erpError;
                    var started=state.Clock.GetUtcNow();
                    int added=0,existing=0,conflicts=0;
                    string? exportError=null;
                    try {
                        _pending=await local.CountPendingPrintedRollsAsync(ct);
                        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        deadline.CancelAfter(options.RemoteOperationTimeoutMs);
                        var token=deadline.Token;
                        await using var connection=await _remote.OpenAsync(token);
                        await _remote.CheckAccessAsync(connection,token);
                        var rows=await local.ReadExportablePrintedRollsAsync(options.SyncBatchSize,_after,false,token);
                        foreach(var row in rows) {
                            switch(await SynchronizeAsync(connection,row,false,token)) {
                                case PrintedRollWrite.Added: added++;break;
                                case PrintedRollWrite.Existing: existing++;break;
                                case PrintedRollWrite.Conflict: conflicts++;break;
                            }
                            _after=row.Job.Id;
                        }
                        if(rows.Length<options.SyncBatchSize)_after=null;
                        if(added+existing>0)_pending=await local.CountPendingPrintedRollsAsync(token);

                        if(started>=_nextAudit) {
                            int limit=Math.Min(options.SyncBatchSize,32);
                            var acknowledged=await local.ReadExportablePrintedRollsAsync(limit,_auditAfter,true,token);
                            var counts=await _remote.FindQrCountsAsync(connection,acknowledged.Select(row=>row.Qr!),token);
                            foreach(var row in acknowledged) {
                                long matches=counts.GetValueOrDefault(row.Qr!);
                                if(matches>1)conflicts++;
                                else if(matches==0)
                                    switch(await SynchronizeAsync(connection,row,true,token)) {
                                        case PrintedRollWrite.Added: added++;break;
                                        case PrintedRollWrite.Conflict: conflicts++;break;
                                    }
                                _auditAfter=row.Job.Id;
                            }
                            if(acknowledged.Length<limit) {
                                _auditAfter=null;
                                _nextAudit=state.Clock.GetUtcNow().AddMinutes(1);
                            }
                        }
                    } catch(Exception ex) when(!ct.IsCancellationRequested) {
                        exportError=ErrorText(ex);
                    }
                    var attempt=new PrintSyncAttempt(started,added,existing,conflicts,exportError);
                    if(_lastAttempt is null||exportError is not null||_lastAttempt.Error is not null||added+existing+conflicts>0)
                        _lastAttempt=attempt;
                    PublishStatus(attempt);
                } finally {_sync.Release();}
                await Task.Delay(options.SyncPollMs,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }

    public async Task<PrintedRollReconciliation> ReconcileAsync(PrintedRollBatch batch,bool send,CancellationToken ct) {
        ArticleProductionRepository.RequireStoredEkn(batch.Ekn);
        if(batch.Number<1||batch.Date==DateOnly.MinValue)throw new ArgumentException("Выберите номер и дату партии.");
        await _sync.WaitAsync(ct);
        var started=state.Clock.GetUtcNow();
        int withoutQr=0,already=0,missing=0,added=0,conflicts=0;
        string? error=null;
        try {
            var rows=await local.ReadPrintedRollBatchAsync(batch,ct);
            await using var connection=await _remote.OpenAsync(ct);
            var remote=await _remote.ReadBatchAsync(connection,batch,ct);
            var labels=rows.Select(row=>(Row:row,Label:PrintedRollLabel.From(row,_productionZone))).Where(entry=>entry.Label is not null).ToArray();
            withoutQr=rows.Length-labels.Length;
            var candidates=labels.Select(entry=>entry.Label!.Qr).ToHashSet(StringComparer.Ordinal);
            if(send) {
                foreach(var (row,label) in labels) {
                    switch(await SynchronizeAsync(connection,row,false,ct,label)) {
                        case PrintedRollWrite.Added:added++;break;
                        case PrintedRollWrite.Existing:already++;break;
                        case PrintedRollWrite.Conflict:conflicts++;break;
                    }
                }
            } else {
                var counts=await _remote.FindQrCountsAsync(connection,candidates,ct);
                foreach(var (_,label) in labels) {
                    switch(counts.GetValueOrDefault(label!.Qr)) {
                        case 0:missing++;break;
                        case 1:already++;break;
                        default:conflicts++;break;
                    }
                }
            }
            _pending=await local.CountPendingPrintedRollsAsync(ct);
            int remoteOnly=remote.Distinct(StringComparer.Ordinal).Count(qr=>!candidates.Contains(qr));
            return new(rows.Length,withoutQr,already,added,remoteOnly,conflicts,missing);
        } catch(Exception ex) {
            error=ErrorText(ex);
            throw;
        } finally {
            _lastAttempt=new(started,added,already,conflicts,error,send?null:missing);
            PublishStatus(_lastAttempt);
            _sync.Release();
        }
    }

    private async Task<PrintedRollWrite> SynchronizeAsync(SqlConnection connection,ReplicatedPrintJob row,bool acknowledged,CancellationToken ct,PrintedRollLabel? label=null) {
        label??=PrintedRollLabel.From(row,_productionZone);
        if(label is null)return PrintedRollWrite.Conflict;
        var result=await _remote.WriteAsync(connection,label,ct);
        if(result==PrintedRollWrite.Conflict)return result;
        if(!acknowledged)await local.AcknowledgeAsync([row],ct);
        if(!acknowledged||result==PrintedRollWrite.Added)_lastSync=state.Clock.GetUtcNow();
        return result;
    }

    private void PublishStatus(PrintSyncAttempt attempt) {
        string? error=_erpError;
        if(attempt.Error is not null)error=Append(error,"Запись этикеток: "+attempt.Error);
        if(attempt.Conflicts>0)error=Append(error,$"Конфликт QR: {attempt.Conflicts}.");
        state.SetSynchronization(attempt.Error is null,_pending,_lastSync,error,_erpConnected,_lastAttempt);
    }

    private static string Append(string? first,string message)=>first is null?message:first+" · "+message;
    private static string ErrorText(Exception error)=>error is OperationCanceledException?"Истекло время ожидания.":error.Message;
}
