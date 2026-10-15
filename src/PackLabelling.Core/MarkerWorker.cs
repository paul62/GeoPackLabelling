using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public enum MarkerAction { PrintOnly, PrintAndApply, ApplyLast, Reset }
public sealed record MarkerWork(MarkerAction Action,string RequestKey,UnitData? Unit,TaskCompletionSource Completion);

public sealed class MarkerWorker(MarkerOptions options,EquipmentOptions settings,RuntimeState state,
    IProductionRepository repository,IPrintRenderer renderer,PrintWorker printer,PlcBus bus) : BackgroundService {
    private readonly Channel<MarkerWork> _queue=Channel.CreateBounded<MarkerWork>(new BoundedChannelOptions(1) {SingleReader=true});
    private int _reserved;
    private PrintJob? _lastPrinted;
    public MarkerId Id=>options.Id;
    public bool TryQueue(MarkerAction action,string requestKey,UnitData? unit,out Task completion) {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion=result.Task;
        if(Interlocked.CompareExchange(ref _reserved,1,0)!=0) return false;
        state.Marker(Id,v=>v with {Busy=true});
        if(_queue.Writer.TryWrite(new(action,requestKey,unit,result)))return true;
        Interlocked.Exchange(ref _reserved,0);
        state.Marker(Id,v=>v with {Busy=false});
        return false;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            await foreach(var work in _queue.Reader.ReadAllAsync(stoppingToken)) {
                try { await ProcessAsync(work,stoppingToken); work.Completion.TrySetResult(); }
                catch(Exception ex) {
                    state.Marker(Id,v=>v with {Phase="Ошибка",Error=ex.Message});
                    state.Log(Zone,ex.Message,"Ошибка");
                    work.Completion.TrySetException(ex);
                } finally {
                    state.Marker(Id,v=>v with {Busy=false});
                    Interlocked.Exchange(ref _reserved,0);
                }
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            _queue.Writer.TryComplete();
            while(_queue.Reader.TryRead(out var w))w.Completion.TrySetCanceled(stoppingToken);
        }
    }
    private string Zone=>Id==MarkerId.Roll?"Рулон":Id==MarkerId.PalletSide1?"Поддон · сторона 1":"Поддон · сторона 2";
    private async Task ProcessAsync(MarkerWork work,CancellationToken ct) {
        if(work.Action==MarkerAction.Reset) {
            uint seq=await repository.NextSequenceAsync(ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,seq),ct);
            state.Marker(Id,v=>v with {Phase="Ожидание",Error=null});
            state.Log(Zone,"Команда сброса передана; неопределённые задания не повторяются.","Принято");
            return;
        }
        if(work.Action==MarkerAction.ApplyLast) {
            var pending=_lastPrinted??throw new InvalidOperationException("Нет подтверждённого отпечатка для нанесения.");
            await ApplyAsync(pending,ct);
            return;
        }
        if(_lastPrinted is not null) throw new InvalidOperationException("Предыдущий отпечаток ещё не нанесён.");
        var unit=work.Unit??throw new InvalidOperationException("Нет данных продукта.");
        if(unit.Kind!=(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Неверный тип изделия для маркиратора.");
        var frame=state.Frame(options.ApplicatorPlcId)??throw new IOException("Аппликатор не на связи.");
        if(frame.Fault || !frame.Ready || frame.LabelReady)throw new InvalidOperationException("Аппликатор не готов к новой печати.");
        var job=await repository.GetOrCreateJobAsync(work.RequestKey,Id,unit,ct);
        if(job.Stage==JobStage.Applied)return;
        if(job.Stage!=JobStage.Queued)throw new InvalidOperationException($"Задание {job.Id}: состояние {job.Stage}; автоматический повтор запрещён.");
        bool possiblyPrinted=false;
        try {
            Phase("Подготовка","Подготовка");
            byte[] bytes=await renderer.RenderAsync(job,ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence),ct);
            Phase("Печать","Печатает");
            await printer.SendAsync(new(job,bytes),ct);
            possiblyPrinted=true;
            Phase("Ожидание отпечатка","Данные переданы");
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.LabelReady&&f.PrintedSequence==job.Sequence,settings.PrintedTimeoutMs,ct);
            await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
            _lastPrinted=job with {Stage=JobStage.Printed};
            state.Marker(Id,v=>v with {Phase="Готов к нанесению",Printer="Готов",CanApply=true,Error=null});
            state.Log(Zone,unit.Number+" — печать подтверждена ПЛК.","Готово");
            if(work.Action==MarkerAction.PrintAndApply)await ApplyAsync(_lastPrinted,ct);
        } catch(Exception ex) {
            if(ex is PrintDeliveryException delivery)possiblyPrinted=delivery.PossiblyDelivered;
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try {await repository.SetJobStageAsync(job.Id,possiblyPrinted?JobStage.Uncertain:JobStage.Failed,ex.Message,save.Token);}
            catch(Exception) {state.SetDatabase(false);}
            if(possiblyPrinted) { _lastPrinted=null;state.Marker(Id,v=>v with {CanApply=false,Printer="Проверить результат"}); }
            throw;
        }
    }
    private void Phase(string phase,string printerState)=>state.Marker(Id,v=>v with {Phase=phase,Printer=printerState,Error=null});
    private async Task ApplyAsync(PrintJob job,CancellationToken ct) {
        try {
            var frame=state.Frame(options.ApplicatorPlcId)??throw new IOException("Аппликатор не на связи.");
            if(!frame.Ready || frame.Fault || !frame.LabelReady || frame.PrintedSequence!=job.Sequence)
                throw new InvalidOperationException("ПЛК не подтверждает готовность текущего отпечатка.");
            Phase("Нанесение","Готов");
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Apply,job.Sequence),ct);
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.AppliedSequence==job.Sequence,settings.ApplyTimeoutMs,ct);
            await repository.SetJobStageAsync(job.Id,JobStage.Applied,null,ct);
            _lastPrinted=null;
            state.Marker(Id,v=>v with {Phase="Готов",Printer="Готов",CanApply=false,Error=null});
            state.Log(Zone,job.Unit.Number+" — нанесение подтверждено, результат сохранён.","Готово");
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try{await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);}catch(Exception){state.SetDatabase(false);}
            _lastPrinted=null;
            state.Marker(Id,v=>v with {CanApply=false});
            throw;
        }
    }
}
