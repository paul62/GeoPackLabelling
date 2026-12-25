using System.Diagnostics;
using System.Data.Common;

namespace PackLabelling.Core;

internal sealed class LocalSqlMonitor(RuntimeState state,EquipmentOptions options) {
    private readonly HashSet<string> failed=new();
    private const string Zone="SQL Server Express";

    public async Task Run(string name,Func<CancellationToken,Task> action,CancellationToken stop) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(5000);
        var timer=Stopwatch.StartNew();
        try {
            await action(deadline.Token);
            if(failed.Remove(name))state.Log(Zone,$"{name}: {timer.ElapsedMilliseconds} мс, успешно","Восстановлено");
            else if(timer.ElapsedMilliseconds>=1000)state.Log(Zone,$"{name}: {timer.ElapsedMilliseconds} мс","Долгая операция");
        } catch(Exception ex) when(!stop.IsCancellationRequested) {
            failed.Add(name);
            var cause=ex.GetBaseException();
            var db=ex as DbException??cause as DbException;
            // Keep the Core project independent of Microsoft.Data.SqlClient.
            int? number=db?.GetType().GetProperty("Number")?.GetValue(db) as int?;
            string kind=number switch {
                1205=>"взаимоблокировка",1222=>"тайм-аут блокировки",-2=>"тайм-аут SQL",
                _ when deadline.IsCancellationRequested=>"лимит операции",
                _=>ex.GetType().Name
            };
            var settings=new DbConnectionStringBuilder{ConnectionString=options.LocalSqlConnectionString};
            string message=ex.Message;
            foreach(string key in new[]{"Password","Pwd"})
                if(settings.TryGetValue(key,out var value)&&value is string secret&&secret.Length>0)
                    message=message.Replace(secret,"[скрыто]",StringComparison.Ordinal);
            string detail=$"{name}: {timer.ElapsedMilliseconds} мс, SQL {number?.ToString()??"—"}, {kind}. {message}";
            state.Log(Zone,detail,"Ошибка");
            throw new IOException(detail,ex);
        }
    }
}
