using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class DatabaseWorker(IProductionRepository repository,RuntimeState state,EquipmentOptions options,IRollRecoveryStore? recovery=null) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        bool recovered=false,initialSelected=false;
        string? missingProduct=null;
        var monitor=new LocalSqlMonitor(state,options);
        bool unavailable=false;
        try {
            while(!ct.IsCancellationRequested) {
                try {
                    long beforeProbe=state.DatabaseFailures;
                    if(!recovered) {
                        await monitor.Run("RecoverAsync",repository.RecoverAsync,ct);
                        recovered=true;
                    }
                    await monitor.Run("PingAsync",async token=>{
                        if(!await repository.PingAsync(token))throw new IOException("База не готова.");
                    },ct);
                    if(recovery is not null)
                        await monitor.Run("ReadRollRecoveriesAsync",async token=>
                            state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(token)),ct);
                    if(!initialSelected)
                        await monitor.Run("InitialProduct",async token=>{
                            if(!options.Simulation&&state.Batches is not null&&repository is ArticleProductionRepository articles) {
                                await articles.TryRestoreConfirmedProductAsync(null,token);
                                initialSelected=true;
                            } else if(!string.IsNullOrWhiteSpace(state.Snapshot().Product.Code)&&!options.Simulation)initialSelected=true;
                            else if(!string.IsNullOrWhiteSpace(options.InitialProductCode))try {
                                state.SetProduct(await repository.GetProductAsync(options.InitialProductCode,token));
                                if(options.Simulation) {
                                    state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Roll,"034827",token));
                                    state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Pallet,"001284",token));
                                }
                                initialSelected=true;
                            } catch(ReferenceDataUnavailableException ex) {
                                if(missingProduct!=ex.Message){state.Log("Артикул",ex.Message,"Выберите артикул");missingProduct=ex.Message;}
                            }
                        },ct);
                    if(!state.ConfirmDatabase(beforeProbe)) {
                        unavailable=true;
                        await Task.Delay(2000,ct);
                        continue;
                    }
                    if(unavailable)state.Log("SQL Server Express","Связь восстановлена. Проверьте задания перед сбросом.","На связи");
                    unavailable=false;
                    // History is display-only. Retain the last snapshot on failure.
                    try {
                        await monitor.Run("ReadHistoryAsync",async token=>
                            state.History(await repository.ReadHistoryAsync(token)),ct);
                    } catch(IOException) when(!ct.IsCancellationRequested) { }
                } catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                  catch(Exception ex) {
                    unavailable=true;
                    state.SetDatabase(false,ex.Message);
                }
                await Task.Delay(2000,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
}
