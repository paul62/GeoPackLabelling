using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class DatabaseWorker(IProductionRepository repository,RuntimeState state,EquipmentOptions options,IRollRecoveryStore? recovery=null) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        bool recovered=false,initialSelected=false;
        string? missingProduct=null;
        try {
            while(!ct.IsCancellationRequested) {
                try {
                    using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    check.CancelAfter(5000);
                    if(!recovered) {await repository.RecoverAsync(check.Token);recovered=true;}
                    bool connected=await repository.PingAsync(check.Token);
                    if(connected) {
                        if(!initialSelected) {
                            if(!string.IsNullOrWhiteSpace(state.Snapshot().Product.Code)&&!options.Simulation)initialSelected=true;
                            else if(!string.IsNullOrWhiteSpace(options.InitialProductCode))try {
                                state.SetProduct(await repository.GetProductAsync(options.InitialProductCode,check.Token));
                                if(options.Simulation) {
                                    state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Roll,"034827",check.Token));
                                    state.SetUnit(await repository.GetUnitAsync(Contracts.UnitKind.Pallet,"001284",check.Token));
                                }
                                initialSelected=true;
                            } catch(ReferenceDataUnavailableException ex) {
                                if(missingProduct!=ex.Message){state.Log("Артикул",ex.Message,"Выберите артикул");missingProduct=ex.Message;}
                            }
                        }
                        state.History(await repository.ReadHistoryAsync(check.Token));
                        if(recovery is not null)state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(check.Token));
                    }
                    state.SetDatabase(connected);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                  catch(Exception ex) {
                    if(state.Snapshot().DatabaseConnected || !recovered)state.Log("SQL Server Express",ex.Message,"Не готова");
                    state.SetDatabase(false);
                }
                await Task.Delay(2000,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
}
