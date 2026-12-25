using System.Reflection;
using PackLabelling.Core;
using PackLabelling.Contracts;

public class SqlOutageChecks:DispatchProxy {
    int starts,pings,unexpected;
    protected override object? Invoke(MethodInfo? method,object?[]? args) {
        switch(method!.Name) {
            case "RecoverAsync":starts++;return Task.CompletedTask;
            case "PingAsync":return ++pings==2?Task.FromException<bool>(new TimeoutException("test-secret")):Task.FromResult(true);
            case "ReadHistoryAsync":return pings==1?Task.FromException<PrintHistoryRow[]>(new TimeoutException("history")):Task.FromResult(Array.Empty<PrintHistoryRow>());
            default:unexpected++;throw new InvalidOperationException(method.Name);
        }
    }
    public static async Task Run() {
        var repository=Create<IProductionRepository,SqlOutageChecks>();
        var fake=(SqlOutageChecks)repository;
        var options=new EquipmentOptions{LocalSqlConnectionString="Password=test-secret"};
        var state=new RuntimeState(options);
        using var worker=new DatabaseWorker(repository,state,options);
        using var timeout=new CancellationTokenSource(15000);
        async Task Until(Func<bool> ready) {
            while(!ready())await Task.Delay(20,timeout.Token);
        }
        await worker.StartAsync(timeout.Token);
        try {
            await Until(()=>state.Snapshot().Journal.Any(j=>j.ToString().Contains("ReadHistoryAsync")));
            if(!state.Snapshot().DatabaseConnected)throw new Exception("History disabled SQL");
            await Until(()=>!state.Snapshot().DatabaseConnected);
            await Until(()=>state.Snapshot().DatabaseConnected);
            var events=state.Snapshot().Journal;
            if(events.Any(j=>j.ToString().Contains("test-secret"))||!events.Any(j=>j.ToString().Contains("Связь восстановлена"))||
                fake.starts!=1||fake.unexpected!=0)throw new Exception("Unexpected replay or missing/redaction failure in diagnostics");
        } finally {await worker.StopAsync(CancellationToken.None);}
    }
}
