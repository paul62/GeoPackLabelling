using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public enum MarkerAction { PrintOnly, PrintAndApply, ApplyLast, Reset }
public sealed record MarkerWork(MarkerAction Action,string RequestKey,UnitData? Unit,PlcPermit Permit,TaskCompletionSource Completion);

public sealed class MarkerWorker(MarkerOptions options,EquipmentOptions settings,RuntimeState state,
    IProductionRepository repository,IPrintRenderer renderer,PrintWorker printer,PlcBus bus) : BackgroundService {
    private readonly Channel<MarkerWork> _queue=Channel.CreateBounded<MarkerWork>(new BoundedChannelOptions(1) {SingleReader=true});
    private int _reserved;
    private PrintJob? _lastPrinted;
    private PlcPermit? _lastPrintedPermit;
    public MarkerId Id=>options.Id;
    public bool TryQueue(MarkerAction action,string requestKey,UnitData? unit,out Task completion) {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion=result.Task;
        var permit=state.RequirePlc(options.ApplicatorPlcId);
        if(Interlocked.CompareExchange(ref _reserved,1,0)!=0) return false;
        if(!state.TryReserveMarker(Id)){Interlocked.Exchange(ref _reserved,0);return false;}
        if(_queue.Writer.TryWrite(new(action,requestKey,unit,permit,result)))return true;
        Interlocked.Exchange(ref _reserved,0);
        state.Marker(Id,v=>v with {Busy=false});
        return false;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            while(!stoppingToken.IsCancellationRequested) {
                await CheckPendingAsync(stoppingToken);
                if(!_queue.Reader.TryRead(out var work)){await Task.Delay(50,stoppingToken);continue;}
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
    private async Task CheckPendingAsync(CancellationToken ct) {
        if(_lastPrinted is null||_lastPrintedPermit is null)return;
        try{state.RequirePlc(options.ApplicatorPlcId,_lastPrintedPermit.Generation,_lastPrintedPermit.Frame.RunEpoch);}
        catch(IOException ex) {
            try{await repository.SetJobStageAsync(_lastPrinted.Id,JobStage.Uncertain,ex.Message,ct);}
            catch(Exception) when(!ct.IsCancellationRequested){state.SetDatabase(false);}
            _lastPrinted=null;_lastPrintedPermit=null;
            state.Marker(Id,v=>v with {CanApply=false,Phase="Проверить результат",Printer="Проверить результат",Error=ex.Message});
            state.Log(Zone,"Потерян контроль ПЛК после печати; автоматическое нанесение запрещено.","Проверить результат");
        }
    }
    private async Task ProcessAsync(MarkerWork work,CancellationToken ct) {
        var permit=state.RequirePlc(options.ApplicatorPlcId,work.Permit.Generation,work.Permit.Frame.RunEpoch);
        if(work.Action==MarkerAction.Reset) {
            uint seq=await repository.NextSequenceAsync(ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,seq),ct,permit);
            state.Marker(Id,v=>v with {Phase="Ожидание",Error=null});
            state.Log(Zone,"Команда сброса передана; неопределённые задания не повторяются.","Принято");
            return;
        }
        if(work.Action==MarkerAction.ApplyLast) {
            var pending=_lastPrinted??throw new InvalidOperationException("Нет подтверждённого отпечатка для нанесения.");
            await ApplyAsync(pending,_lastPrintedPermit??throw new IOException("Нет разрешения текущего запуска ПЛК."),ct);
            return;
        }
        if(_lastPrinted is not null) throw new InvalidOperationException("Предыдущий отпечаток ещё не нанесён.");
        var unit=work.Unit??throw new InvalidOperationException("Нет данных продукта.");
        if(unit.Kind!=(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Неверный тип изделия для маркиратора.");
        var frame=permit.Frame;
        if(frame.Fault || !frame.Ready || frame.LabelReady)throw new InvalidOperationException("Аппликатор не готов к новой печати.");
        var job=await repository.GetOrCreateJobAsync(work.RequestKey,Id,unit,ct);
        if(job.Stage==JobStage.Applied)return;
        if(job.Stage!=JobStage.Queued)throw new InvalidOperationException($"Задание {job.Id}: состояние {job.Stage}; автоматический повтор запрещён.");
        bool possiblyPrinted=false;
        try {
            Phase("Подготовка","Подготовка");
            byte[] bytes=await renderer.RenderAsync(job,ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence),ct,permit);
            state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch);
            Phase("Печать","Печатает");
            await printer.SendAsync(new(job,bytes),ct);
            possiblyPrinted=true;
            Phase("Ожидание отпечатка","Данные переданы");
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.LabelReady&&f.PrintedSequence==job.Sequence,settings.PrintedTimeoutMs,ct,permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
            _lastPrinted=job with {Stage=JobStage.Printed};
            _lastPrintedPermit=permit;
            state.Marker(Id,v=>v with {Phase="Готов к нанесению",Printer="Готов",CanApply=true,Error=null});
            state.Log(Zone,unit.Number+" — печать подтверждена ПЛК.","Готово");
            if(work.Action==MarkerAction.PrintAndApply)await ApplyAsync(_lastPrinted,permit,ct);
        } catch(Exception ex) {
            if(ex is PrintDeliveryException delivery)possiblyPrinted=delivery.PossiblyDelivered;
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try {await repository.SetJobStageAsync(job.Id,possiblyPrinted?JobStage.Uncertain:JobStage.Failed,ex.Message,save.Token);}
            catch(Exception) {state.SetDatabase(false);}
            if(possiblyPrinted) { _lastPrinted=null;_lastPrintedPermit=null;state.Marker(Id,v=>v with {CanApply=false,Printer="Проверить результат"}); }
            throw;
        }
    }
    private void Phase(string phase,string printerState)=>state.Marker(Id,v=>v with {Phase=phase,Printer=printerState,Error=null});
    private async Task ApplyAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!frame.Ready || frame.Fault || !frame.LabelReady || frame.PrintedSequence!=job.Sequence)
                throw new InvalidOperationException("ПЛК не подтверждает готовность текущего отпечатка.");
            Phase("Нанесение","Готов");
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Apply,job.Sequence),ct,permit);
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.AppliedSequence==job.Sequence,settings.ApplyTimeoutMs,ct,permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Applied,null,ct);
            _lastPrinted=null;_lastPrintedPermit=null;
            state.Marker(Id,v=>v with {Phase="Готов",Printer="Готов",CanApply=false,Error=null});
            state.Log(Zone,job.Unit.Number+" — нанесение подтверждено, результат сохранён.","Готово");
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try{await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);}catch(Exception){state.SetDatabase(false);}
            _lastPrinted=null;_lastPrintedPermit=null;
            state.Marker(Id,v=>v with {CanApply=false});
            throw;
        }
    }
}

