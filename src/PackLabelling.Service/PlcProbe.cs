using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

internal static class PlcProbe {
    public static async Task RunAsync(EquipmentOptions options,string id,int seconds) {
        if(options.Simulation)throw new ArgumentException("Для проверки реального ПЛК укажите Simulation=false.");
        if(seconds is < 1 or > 86400)throw new ArgumentException("--probe-seconds должен быть от 1 до 86400.");
        var plc=options.Plcs.SingleOrDefault(p=>p.Id==id)??throw new ArgumentException("ПЛК не найден в конфигурации: "+id);
        plc.ValidateOpcUa();options.OpcUa.Validate();
        var context=await OpcUaClientContext.CreateAsync(options.OpcUa,CancellationToken.None);
        var state=new RuntimeState(new EquipmentOptions{Simulation=false,Plcs=[plc],Markers=[]});
        using var worker=new PlcWorker(plc,()=>new OpcUaTransport(plc,options.OpcUa,context),state);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;stop.Cancel();};
        Console.CancelKeyPress+=cancel;
        bool runningObserved=false;
        Console.WriteLine($"Проверка {id}: только чтение OPC UA; SQL, принтеры и запись команд не запускаются. Ctrl+C — завершение.");
        Console.WriteLine("Сертификат клиента: "+context.PublicCertificatePath);
        try {
            await worker.StartAsync(CancellationToken.None);
            PlcView? previous=null;
            while(!stop.IsCancellationRequested) {
                var current=state.Snapshot().Plcs.Single();
                runningObserved|=current.CanCommand;
                if(previous is null||current.Execution!=previous.Execution||current.Connected!=previous.Connected||
                    current.Heartbeat!=previous.Heartbeat||current.RunEpoch!=previous.RunEpoch||current.Error!=previous.Error) {
                    Console.WriteLine($"{DateTimeOffset.Now:O} UA={current.Connected} RUN={current.Execution} Heartbeat={current.Heartbeat} Epoch={current.RunEpoch} {current.Error}");
                    previous=current;
                }
                await Task.Delay(100,stop.Token);
            }
        } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        finally {Console.CancelKeyPress-=cancel;await worker.StopAsync(CancellationToken.None);}
        if(!runningObserved)throw new IOException("За время проверки выполнение программы ПЛК не подтверждено.");
        Console.WriteLine("Наблюдение завершено. RUN/heartbeat был подтверждён. Передача и исполнение команд этим режимом не проверяются.");
    }
}
