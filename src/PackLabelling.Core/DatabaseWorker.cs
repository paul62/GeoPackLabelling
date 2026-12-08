using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class DatabaseWorker(IProductionRepository repository,RuntimeState state,EquipmentOptions options,IRollRecoveryStore? recovery=null) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        bool recovered=false,initialSelected=false;
        string? missingProduct=null;
        var connection=new System.Data.Common.DbConnectionStringBuilder{ConnectionString=options.LocalSqlConnectionString};
        string? password=Convert.ToString(connection.ContainsKey("Password")?connection["Password"]:
            connection.ContainsKey("Pwd")?connection["Pwd"]:null);
        try {
            while(!ct.IsCancellationRequested) {
                try {
                    using var check=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    check.CancelAfter(5000);
                    if(!recovered) {await repository.RecoverAsync(check.Token);recovered=true;}
                    bool connected=await repository.PingAsync(check.Token);
                    if(connected) {
                        if(!initialSelected) {
                            if(!options.Simulation&&state.Batches is not null&&repository is ArticleProductionRepository articles) {
                                await articles.TryRestoreConfirmedProductAsync(null,check.Token);
                                initialSelected=true;
                            } else if(!string.IsNullOrWhiteSpace(state.Snapshot().Product.Code)&&!options.Simulation)initialSelected=true;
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
                  catch(OperationCanceledException){state.SetDatabase(false,"Истекло время проверки локальной базы.");}
                  catch(Exception ex) {
                    string error=string.IsNullOrEmpty(password)?ex.Message:ex.Message.Replace(password,"[скрыто]",StringComparison.Ordinal);
                    if(state.Snapshot().DatabaseConnected || !recovered)state.Log("SQL Server Express",error,"Не готова");
                    state.SetDatabase(false,error);
                }
                await Task.Delay(2000,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
}
