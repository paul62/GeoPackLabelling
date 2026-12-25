using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class DatabaseReplicationWorker(ILocalReplicationStore local,IRemoteProductionStore remote,
    EquipmentOptions options,RuntimeState state) : BackgroundService {
    private DateTimeOffset _nextCacheRefresh=DateTimeOffset.MinValue;
    private DateTimeOffset? _lastSynchronized;

    protected override async Task ExecuteAsync(CancellationToken ct) {
        bool wasConnected=false;
        var monitor=new LocalSqlMonitor(state,options);
        try {
            while(!ct.IsCancellationRequested) {
                long pending=0;
                try { await monitor.Run("PendingCountAsync",async token=>{pending=await local.PendingCountAsync(token);},ct); }
                catch(OperationCanceledException) when(ct.IsCancellationRequested) { break; }
                catch(Exception ex) {
                    state.SetSynchronization(false,0,_lastSynchronized,"Локальная SQL Server Express: "+ex.Message);
                    await Task.Delay(options.SyncPollMs,ct);continue;
                }
                try {
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(options.RemoteOperationTimeoutMs);
                    if(!await remote.PingAsync(deadline.Token))throw new IOException("Проверьте схему синхронизации в MS SQL Server.");
                    var batch=await local.ReadPendingAsync(options.SyncBatchSize,deadline.Token);
                    if(batch.Length>0) {
                        await remote.WriteJobsAsync(batch,deadline.Token);
                        // Acknowledge only after the remote transaction committed. New local versions stay pending.
                        await local.AcknowledgeAsync(batch,ct);
                        _lastSynchronized=DateTimeOffset.UtcNow;
                        pending=await local.PendingCountAsync(ct);
                    }
                    state.SetSynchronization(true,pending,_lastSynchronized,null);
                    if(!wasConnected)state.Log("MS SQL","Связь восстановлена. Синхронизация включена.","На связи");
                    wasConnected=true;
                    var demand=local.GetReferenceDemand();
                    if(DateTimeOffset.UtcNow>=_nextCacheRefresh||demand.ProductCodes.Length>0||demand.Units.Length>0) {
                        _nextCacheRefresh=DateTimeOffset.UtcNow.AddMilliseconds(options.CacheRefreshMs);
                        var codes=options.OfflineProductCodes.Append(options.InitialProductCode).Append(state.Snapshot().Product.Code)
                            .Where(c=>!string.IsNullOrWhiteSpace(c)).Distinct().ToArray();
                        using var refresh=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        refresh.CancelAfter(options.RemoteOperationTimeoutMs);
                        var references=await remote.ReadReferencesAsync(codes,options.CacheUnitLimitPerProduct,demand,refresh.Token);
                        await local.CacheAsync(references,ct);
                    }
                } catch(OperationCanceledException) when(ct.IsCancellationRequested) { break; }
                catch(Exception ex) {
                    pending=await CountOrPreviousAsync(pending,ct);
                    state.SetSynchronization(false,pending,_lastSynchronized,ex.Message);
                    if(wasConnected)state.Log("MS SQL","Нет связи или ошибка синхронизации. Работа по локальным данным: "+ex.Message,"Автономно");
                    wasConnected=false;
                }
                await Task.Delay(options.SyncPollMs,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }
    private async Task<long> CountOrPreviousAsync(long previous,CancellationToken ct) {
        try { return await local.PendingCountAsync(ct); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
        catch(Exception) { return previous; }
    }
}
