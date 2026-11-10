using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public enum MarkerAction { PrintOnly, PrintAndApply, ApplyLast, Reset, RetryApplication }
public sealed record MarkerWork(MarkerAction Action,string RequestKey,UnitData? Unit,PlcPermit Permit,TaskCompletionSource Completion,Guid? FailedJob=null);

public sealed class MarkerWorker(MarkerOptions options,EquipmentOptions settings,RuntimeState state,
    IProductionRepository repository,IPrintRenderer renderer,PrintWorker printer,PlcBus bus,IRollRecoveryStore? recovery=null) : BackgroundService {
    private readonly Channel<MarkerWork> _queue=Channel.CreateBounded<MarkerWork>(new BoundedChannelOptions(1) {SingleReader=true});
    private int _reserved;
    private PrintJob? _lastPrinted;
    private string? _pendingInvalidation;
    public void InvalidatePending(string reason) {
        Interlocked.Exchange(ref _pendingInvalidation,reason);
        state.Marker(Id,v=>v with{CanApply=false,Error=reason,Phase="Проверить результат"});
    }
    private PlcPermit? _lastPrintedPermit;
    public MarkerId Id=>options.Id;
    public bool TryQueue(MarkerAction action,string requestKey,UnitData? unit,out Task completion,bool lineOwned=false,Guid? failedJob=null) {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion=result.Task;
        if(!lineOwned&&action is (MarkerAction.PrintOnly or MarkerAction.PrintAndApply)&&state.Batches?.AdmissionReason(state.Snapshot().Product) is not null)return false;
        var permit=state.RequirePlc(options.ApplicatorPlcId);
        if(Interlocked.CompareExchange(ref _reserved,1,0)!=0) return false;
        if(!state.TryReserveMarker(Id,lineOwned,requiresMarking:action!=MarkerAction.Reset)){Interlocked.Exchange(ref _reserved,0);return false;}
        if(_queue.Writer.TryWrite(new(action,requestKey,unit,permit,result,failedJob)))return true;
        Interlocked.Exchange(ref _reserved,0);
        state.Marker(Id,v=>v with {Busy=false});
        return false;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            while(!stoppingToken.IsCancellationRequested) {
                await CheckPendingAsync(stoppingToken);
                if(!_queue.Reader.TryRead(out var work)){await Task.Delay(50,stoppingToken);continue;}
                try { await ProcessAsync(work,stoppingToken); }
                catch(Exception ex) {
                    state.HoldAutomatic(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet,"Проверьте результат и выключите/включите маркировку после ошибки.");
                    state.Marker(Id,v=>v with {Phase="Ошибка",Error=ex.Message});
                    state.Log(Zone,ex.Message,"Ошибка");
                    work.Completion.TrySetException(ex);
                } finally {
                    Interlocked.Exchange(ref _reserved,0);
                    state.Marker(Id,v=>v with {Busy=false});
                }
                work.Completion.TrySetResult();
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            _queue.Writer.TryComplete();
            while(_queue.Reader.TryRead(out var w))w.Completion.TrySetCanceled(stoppingToken);
        }
    }
    private string Zone=>Id==MarkerId.Roll?"Рулон":Id==MarkerId.PalletSide1?"Поддон · сторона 1":"Поддон · сторона 2";
    private async Task CheckPendingAsync(CancellationToken ct) {
        if(_lastPrinted is null||_lastPrintedPermit is null){Interlocked.Exchange(ref _pendingInvalidation,null);return;}
        try{
            if(Interlocked.Exchange(ref _pendingInvalidation,null) is {} invalidation)throw new IOException(invalidation);
            var pendingFrame=state.RequirePlc(options.ApplicatorPlcId,_lastPrintedPermit.Generation,_lastPrintedPermit.Frame.RunEpoch).Frame;
            if(pendingFrame.Fault)throw new PlcFaultException(options.ApplicatorPlcId,pendingFrame.FaultCode);
            if(!pendingFrame.LabelPresent)throw new IOException("Потеря этикетки в ожидании запроса наклеивания.");
        }
        catch(IOException ex) {
            try{await repository.SetJobStageAsync(_lastPrinted.Id,JobStage.Uncertain,ex.Message,ct);}
            catch(Exception) when(!ct.IsCancellationRequested){state.SetDatabase(false);}
            _lastPrinted=null;_lastPrintedPermit=null;
            state.HoldAutomatic(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet,"Потерян контроль отпечатка. Проверьте результат и выключите/включите маркировку.");
            state.Marker(Id,v=>v with {CanApply=false,Phase="Проверить результат",Printer="Проверить результат",Error=ex.Message});
            state.Log(Zone,"Потерян контроль ПЛК после печати; автоматическое нанесение запрещено.","Проверить результат");
        }
    }
    private async Task ProcessAsync(MarkerWork work,CancellationToken ct) {
        var permit=state.RequirePlc(options.ApplicatorPlcId,work.Permit.Generation,work.Permit.Frame.RunEpoch);
        if(work.Action==MarkerAction.Reset) {
            uint seq=await repository.NextSequenceAsync(ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,seq),ct,permit);
            await WaitResetAsync(permit,ct);
            state.Marker(Id,v=>v with {Phase="Ожидание",Error=null});
            state.Log(Zone,"Команда сброса передана; неопределённые задания не повторяются.","Принято");
            return;
        }
        if(work.Action==MarkerAction.RetryApplication) {
            if(recovery is null||work.FailedJob is null)throw new InvalidOperationException("Нет сохранённого задания повтора.");
            await ResetForApplicationRetryAsync(permit,ct);
            var retry=await recovery.CreateApplicationRetryAsync(work.FailedJob.Value,ct);
            await PrepareRetryAsync(retry,permit,ct);await ApplyAsync(retry,permit,ct);return;
        }
        if(work.Action==MarkerAction.ApplyLast) {
            var pending=_lastPrinted??throw new InvalidOperationException("Нет подтверждённого отпечатка для нанесения.");
            await ApplyAsync(pending,_lastPrintedPermit??throw new IOException("Нет разрешения текущего запуска ПЛК."),ct);
            return;
        }
        if(_lastPrinted is not null) throw new InvalidOperationException("Предыдущий отпечаток ещё не нанесён.");
        var unit=work.Unit??throw new InvalidOperationException("Нет данных продукта.");
        if(unit.Kind!=(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Неверный тип изделия для маркиратора.");
        if(unit.LabelFields is {} fields && fields.TryGetValue("QREnabled",out var enabled) &&
            (enabled=="1" || string.Equals(enabled,"true",StringComparison.OrdinalIgnoreCase)) &&
            (!fields.TryGetValue("УникКод",out var qr) || string.IsNullOrWhiteSpace(qr)))
            throw new InvalidDataException("Для этого продукта обязателен QR. Алгоритм генерации не настроен; печать запрещена.");
        if(unit.LabelFields is {} labelFields&&labelFields.TryGetValue("УникКод",out var code)&&!string.IsNullOrWhiteSpace(code))QrRules.Validate(code);
        var frame=permit.Frame;
        if(frame.Fault || !frame.Ready || frame.LabelReady)throw new InvalidOperationException("Аппликатор не готов к новой печати.");
        for(int attempt=1;attempt<=options.MaxPrintAttempts;attempt++) {
            string key=attempt==1?work.RequestKey:work.RequestKey+"/print-attempt/"+attempt;
            var job=await repository.GetOrCreateJobAsync(key,Id,unit,ct);
            if(job.Stage==JobStage.Applied)return;
            if(job.Stage!=JobStage.Queued)throw new InvalidOperationException($"Задание {job.Id}: состояние {job.Stage}; автоматический повтор запрещён.");
            bool possiblyPrinted=false,preparationConfirmed=false;
            try {
                Phase($"Подготовка · {attempt}/{options.MaxPrintAttempts}","Подготовка");
                byte[] bytes=await renderer.RenderAsync(job,ct);
                await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence),ct,permit);
                // This acknowledgement means the PLC has checked sensors and enabled the air assist.
                await bus.WaitAsync(options.ApplicatorPlcId,f=>f.PrintPermitSequence==job.Sequence&&f.Cycle==ApplicatorStep.Printing,
                    settings.PrepareAckTimeoutMs,ct,permit);
                var beforeSend=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
                if(beforeSend.Fault||!beforeSend.HomePosition||beforeSend.PadContact||beforeSend.LowerPosition||beforeSend.LabelPresent)
                    throw new IOException("Датчики аппликатора изменились до отправки печати.");
                Phase($"Печать · {attempt}/{options.MaxPrintAttempts}","Печатает");
                await printer.SendAsync(new(job,bytes),ct);possiblyPrinted=true;
                Phase("Ожидание отпечатка","Данные переданы");
                await bus.WaitAsync(options.ApplicatorPlcId,f=>f.LabelReady&&f.LabelPresent&&f.PrintedSequence==job.Sequence&&f.Cycle==ApplicatorStep.AwaitingApply,
                    settings.PrintedTimeoutMs,ct,permit);
                preparationConfirmed=true;
                await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
                _lastPrinted=job with {Stage=JobStage.Printed};_lastPrintedPermit=permit;
                state.Marker(Id,v=>v with {Phase="Ожидание запроса",Printer="Готов",CanApply=true,Error=null});
                state.Log(Zone,unit.Number+" — отпечаток на подушке, вакуум включён.","Подготовлено");
                if(work.Action==MarkerAction.PrintAndApply)await ApplyAsync(_lastPrinted,permit,ct);
                return;
            } catch(Exception ex) {
                if(ex is PrintDeliveryException delivery)possiblyPrinted=delivery.PossiblyDelivered;
                using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                bool recorded=false;
                try {await repository.SetJobStageAsync(job.Id,possiblyPrinted?JobStage.Uncertain:JobStage.Failed,ex.Message,save.Token);recorded=true;}
                catch(Exception) {state.SetDatabase(false);}
                if(possiblyPrinted){_lastPrinted=null;_lastPrintedPermit=null;state.Marker(Id,v=>v with {CanApply=false,Printer="Проверить результат"});}
                // Only the explicit physical EndOfPrint + missing-label alarm permits a bounded new attempt.
                // Transport errors, heartbeat loss and a mere timeout NEVER trigger reprinting.
                if(recorded&&possiblyPrinted&&!preparationConfirmed&&attempt<options.MaxPrintAttempts&&ex is PlcFaultException {FaultCode:ApplicatorFault.NoLabelAfterPrint}) {
                    var failed=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
                    if(failed.PrintPermitSequence!=job.Sequence)throw;
                    state.Log(Zone,$"Нет этикетки: разрешена попытка {attempt+1}/{options.MaxPrintAttempts}. Предыдущий отпечаток сохранён как неопределённый.","Повтор печати");
                    await Task.Delay(options.PrintRetryDelayMs,ct);
                    await WaitRetrySensorsAsync(permit,ct);
                    await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,await repository.NextSequenceAsync(ct)),ct,permit);
                    await WaitResetAsync(permit,ct);
                    continue;
                }
                throw;
            }
        }
    }
    private async Task WaitRetrySensorsAsync(PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.PrepareAckTimeoutMs);
        while(true) {
            timeout.Token.ThrowIfCancellationRequested();
            var f=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!f.Fault||f.FaultCode!=ApplicatorFault.NoLabelAfterPrint||!f.HomePosition||f.LabelPresent||f.PadContact||f.LowerPosition)
                throw new IOException("Датчики не разрешают повторную попытку печати.");
            if(!f.PrintFinished)return;
            await Task.Delay(50,timeout.Token);
        }
    }
    private async Task WaitResetAsync(PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.PrepareAckTimeoutMs);
        while(true) {
            timeout.Token.ThrowIfCancellationRequested();
            var f=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!f.Fault&&f.Cycle==ApplicatorStep.Idle&&f.HomePosition&&!f.LabelPresent&&!f.PadContact&&!f.LowerPosition)return;
            await Task.Delay(50,timeout.Token);
        }
    }
    private void Phase(string phase,string printerState)=>state.Marker(Id,v=>v with {Phase=phase,Printer=printerState,Error=null});
    private async Task ApplyAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        for(int round=0;;round++) {
            try {await ApplyOnceAsync(job,permit,ct);return;}
            catch(Exception ex) {
                bool positive=ex is PlcFaultException {FaultCode:ApplicatorFault.LabelLost or ApplicatorFault.LowerLimit or ApplicatorFault.LabelNotReleased};
                if(recovery is null)throw;
                if(positive&&round==0&&state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame.AppliedSequence!=job.Sequence) {
                    try {
                        RequireRetryUnit(job);
                        await ResetForApplicationRetryAsync(permit,ct);
                        job=await recovery.CreateApplicationRetryAsync(job.Id,ct);
                        await PrepareRetryAsync(job,permit,ct);continue;
                    } catch(Exception retryError) {state.Log(Zone,retryError.Message,"Проверить аппликатор");}
                }
                state.HoldAutomatic(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet,"Подтвердите результат нанесения и выключите/включите маркировку.");
                state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(ct));
                throw new ApplicationRecoveryRequiredException("Неудачное нанесение. Подтвердите ручное наклеивание или выберите повтор.",ex);
            }
        }
    }
    private async Task ResetForApplicationRetryAsync(PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.ApplicatorCycle.ReturnTimeoutMs);
        while(true) {
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(frame.HomePosition&&!frame.PadContact&&!frame.LowerPosition&&!frame.LabelPresent&&!frame.PrintFinished) {
                if(frame.Fault)await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,await repository.NextSequenceAsync(ct)),ct,permit);
                await WaitResetAsync(permit,ct);return;
            }
            await Task.Delay(50,timeout.Token);
        }
    }
    private void RequireRetryUnit(PrintJob job) {
        var role=Id==MarkerId.Roll?PlcRole.RollLine:Id==MarkerId.PalletSide1?PlcRole.PalletLine:PlcRole.PalletSide2Line;
        var line=PlcAreas.Expand(settings.Plcs).SingleOrDefault(p=>p.Role==role);
        if(line is null)return;
        var frame=state.RequirePlc(line.Id).Frame;
        string original=job.OriginalRequestKey??job.RequestKey;
        if(!original.StartsWith("manual/",StringComparison.Ordinal)&&original!=$"{line.Id}/{line.SequenceEpoch}/{frame.RequestSequence}")throw new IOException("Изменился запрос линии. Повтор прежнего задания запрещён.");
        if(!frame.Request||!frame.ApplyRequest||frame.ApplyRequestSequence!=frame.RequestSequence||frame.UnitNumber.ToString(line.NumberFormat)!=job.Unit.Number||frame.ProductCode!=job.Unit.Product.Code)
            throw new IOException("Линия изменила запрос или изделие. Повтор запрещён.");
    }
    private async Task PrepareRetryAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        bool sent=false;
        try {
            RequireRetryUnit(job);
            Phase("Повторная подготовка","Подготовка");var bytes=await renderer.RenderAsync(job,ct);
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.AnnouncePrint,job.Sequence),ct,permit);
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.PrintPermitSequence==job.Sequence&&f.Cycle==ApplicatorStep.Printing,settings.PrepareAckTimeoutMs,ct,permit);
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!frame.HomePosition||frame.LabelPresent||frame.PadContact||frame.LowerPosition||frame.Fault)throw new IOException("Датчики изменились до повторной печати.");
            await printer.SendAsync(new(job,bytes),ct);sent=true;
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.LabelReady&&f.LabelPresent&&f.PrintedSequence==job.Sequence&&f.Cycle==ApplicatorStep.AwaitingApply,settings.PrintedTimeoutMs,ct,permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
            _lastPrinted=job with{Stage=JobStage.Printed};_lastPrintedPermit=permit;
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(3000);
            await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);throw;
        }
    }
    private async Task ApplyOnceAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!frame.Ready || frame.Fault || !frame.LabelReady || !frame.LabelPresent || !frame.HomePosition || frame.PadContact || frame.LowerPosition || frame.Cycle!=ApplicatorStep.AwaitingApply || frame.PrintedSequence!=job.Sequence)
                throw new InvalidOperationException("ПЛК не подтверждает готовность текущего отпечатка.");
            Phase("Нанесение","Готов");
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Apply,job.Sequence),ct,permit);
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.AppliedSequence==job.Sequence&&f.Cycle==ApplicatorStep.Idle&&f.HomePosition&&!f.LabelPresent,settings.ApplyTimeoutMs,ct,permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Applied,null,ct);
            _lastPrinted=null;_lastPrintedPermit=null;
            state.Marker(Id,v=>v with {Phase="Готов",Printer="Готов",CanApply=false,Error=null});
            state.Log(Zone,job.Unit.Number+" — нанесение подтверждено, результат сохранён.","Готово");
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try{await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);}catch(Exception){state.SetDatabase(false);}
            _lastPrinted=null;_lastPrintedPermit=null;
            state.HoldAutomatic(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet,"Потерян контроль отпечатка. Проверьте результат и выключите/включите маркировку.");
            state.Marker(Id,v=>v with {CanApply=false});
            throw;
        }
    }
}



public sealed class ApplicationRecoveryRequiredException(string message,Exception inner):IOException(message,inner);
