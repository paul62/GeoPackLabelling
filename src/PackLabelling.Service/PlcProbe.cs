using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

namespace PackLabelling.Service;

internal static class PlcProbe {
    public static async Task RunAsync(EquipmentOptions options,string id,int seconds) {
        if(options.Simulation)throw new ArgumentException("Для проверки реального ПЛК укажите Simulation=false.");
        if(seconds is < 1 or > 86400)throw new ArgumentException("--probe-seconds должен быть от 1 до 86400.");
        var plc=options.Plcs.SingleOrDefault(p=>p.Id==id)??throw new ArgumentException("ПЛК не найден в конфигурации: "+id);
        plc.ValidateConnection();
        var context=plc.Protocol=="S7"?null:await OpcUaClientContext.CreateAsync(options.OpcUa,CancellationToken.None);
        var state=new RuntimeState(new EquipmentOptions{Simulation=false,Plcs=[plc],Markers=[]});
        using var worker=new PlcWorker(plc,plc.Protocol=="S7"?()=>new S7Transport(plc):()=>new OpcUaTransport(plc,options.OpcUa,context!),state);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;stop.Cancel();};
        Console.CancelKeyPress+=cancel;
        bool runningObserved=false;
        Console.WriteLine($"Проверка {id}: только чтение {plc.Protocol}; SQL, принтеры и запись команд не запускаются. Ctrl+C — завершение.");
        Console.WriteLine("Протокол: "+plc.Protocol);if(context is not null)Console.WriteLine("Сертификат клиента: "+context.PublicCertificatePath);
        try {
            await worker.StartAsync(CancellationToken.None);
            PlcView? previous=null;string? previousCycle=null;
            while(!stop.IsCancellationRequested) {
                var current=state.Snapshot().Plcs.Single();
                runningObserved|=current.CanCommand;
                var frame=state.Frame(id);
                string cycle=$"Product={frame?.ProductCode} Prepare={frame?.Request}/{frame?.RequestSequence} Apply={frame?.ApplyRequest}/{frame?.ApplyRequestSequence} Cycle={frame?.Cycle} Alarm={frame?.FaultCode} Permit={frame?.PrintPermitSequence} Printed={frame?.PrintedSequence} Applied={frame?.AppliedSequence} Home={frame?.HomePosition} Label={frame?.LabelPresent} Pad={frame?.PadContact} Lower={frame?.LowerPosition}";
                if(previous is null||current.Execution!=previous.Execution||current.Connected!=previous.Connected||
                    current.Heartbeat!=previous.Heartbeat||current.RunEpoch!=previous.RunEpoch||current.Error!=previous.Error||cycle!=previousCycle) {
                    Console.WriteLine($"{DateTimeOffset.Now:O} LINK={current.Connected} RUN={current.Execution} Heartbeat={current.Heartbeat} Epoch={current.RunEpoch} {cycle} {current.Error}");
                    previous=current;previousCycle=cycle;
                }
                await Task.Delay(100,stop.Token);
            }
        } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        finally {Console.CancelKeyPress-=cancel;await worker.StopAsync(CancellationToken.None);}
        if(!runningObserved)throw new IOException("За время проверки выполнение программы ПЛК не подтверждено.");
        Console.WriteLine("Наблюдение завершено. RUN/heartbeat был подтверждён. Передача и исполнение команд этим режимом не проверяются.");
    }
}
