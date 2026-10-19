using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class DatabaseWorker(IProductionRepository repository,RuntimeState state,EquipmentOptions options,IRollRecoveryStore? recovery=null) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        bool initialized=false;
        try {
            while(!ct.IsCancellationRequested) {
                try {
                    using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    check.CancelAfter(5000);
                    if(!initialized) {
                        await repository.RecoverAsync(check.Token);
                        state.SetProduct(await repository.GetProductAsync(options.InitialProductCode,check.Token));
                        if(options.Simulation) {
                            state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Roll,"034827",check.Token));
                            state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Pallet,"001284",check.Token));
                        }
                        initialized=true;
                    }
                    bool connected=await repository.PingAsync(check.Token);
                    if(connected) {
                        state.History(await repository.ReadHistoryAsync(check.Token));
                        if(recovery is not null)state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(check.Token));
                    }
                    state.SetDatabase(connected);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                  catch(Exception ex) {
                    if(state.Snapshot().DatabaseConnected || !initialized)state.Log("SQL Server Express",ex.Message,"Не готова");
                    state.SetDatabase(false);
                }
                await Task.Delay(2000,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
}
