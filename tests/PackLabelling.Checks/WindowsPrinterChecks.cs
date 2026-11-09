using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class WindowsPrinterChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private sealed class Catalog : IWindowsPrinterCatalog {
        public TaskCompletionSource<WindowsPrinterCatalogView> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<WindowsPrinterCatalogView> ReadAsync(CancellationToken ct)=>Result.Task.WaitAsync(ct);
    }
    public static async Task ServiceCatalogRoundTrip() {
        var state=new RuntimeState(new());var catalog=new Catalog();var repository=new SimulationRepository();
        var commands=new OperatorCommands(state,repository,[],windowsPrinters:catalog);
        var query=commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),default);
        string queue="PM43 — "+new string('Ж',90);
        catalog.Result.SetResult(new([queue,"PM43 — Поддон 1"],"DOMAIN\\EquipmentService"));
        var reply=await query;var wire=JsonSerializer.SerializeToUtf8Bytes(reply,WireJson.Options);
        var round=JsonSerializer.Deserialize<UiReply>(wire,WireJson.Options)!;
        Check(round.Accepted&&round.WindowsPrinters?.Names[0]==queue&&round.WindowsPrinters.Account=="DOMAIN\\EquipmentService"&&repository.Jobs.Length==0,
            "Printer catalog was truncated, queried from UI identity, or performed production work.");
    }
    public static async Task EnumerationDoesNotBlockCommands() {
        var state=new RuntimeState(new());var catalog=new Catalog();var commands=new OperatorCommands(state,new SimulationRepository(),[],windowsPrinters:catalog);
        var pending=commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),default);
        var paused=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SetMarking,UnitKind:UnitKind.Roll,Enabled:false),default).WaitAsync(TimeSpan.FromSeconds(1));
        Check(paused.Accepted&&!pending.IsCompleted,"A spooler lookup held the production command gate.");
        catalog.Result.SetResult(new([],"service"));Check((await pending).Accepted,"Empty service catalog was treated as a production fault.");
    }
    public static async Task CatalogFailureIsReadOnly() {
        var state=new RuntimeState(new());var repository=new SimulationRepository();var catalog=new Catalog();
        catalog.Result.SetException(new IOException("Spooler unavailable"));
        var commands=new OperatorCommands(state,repository,[],windowsPrinters:catalog);
        var reply=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.ListWindowsPrinters),default);
        Check(!reply.Accepted&&reply.WindowsPrinters is null&&reply.Message=="Spooler unavailable"&&repository.Jobs.Length==0,
            "A failed printer list cleared stored data or started a print.");
    }
}
