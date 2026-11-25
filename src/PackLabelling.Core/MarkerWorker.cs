using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public enum MarkerAction { PrintOnly, PrintAndApply, ApplyLast, Reset, RetryApplication }
public sealed record MarkerWork(MarkerAction Action,string RequestKey,UnitData? Unit,PlcPermit Permit,TaskCompletionSource Completion,Guid? FailedJob=null,CancellationToken PreparationToken=default,bool LineOwned=false,Action? VerifyApply=null);

public sealed class MarkerWorker(MarkerOptions options,EquipmentOptions settings,RuntimeState state,
    IProductionRepository repository,IPrintRenderer renderer,PrintWorker printer,PlcBus bus,IRollRecoveryStore? recovery=null) : BackgroundService {
    private readonly ApplicatorPrintPreparation _preparation=new(options,settings,state,renderer,bus);
    private readonly Channel<MarkerWork> _queue=Channel.CreateBounded<MarkerWork>(new BoundedChannelOptions(1) {SingleReader=true});
    private int _reserved;
    private PrintJob? _lastPrinted;
    private bool _lastPrintedForManualApply;
    private string? _pendingInvalidation;
    public void InvalidatePending(string reason) {
        Interlocked.Exchange(ref _pendingInvalidation,reason);
        state.Marker(Id,v=>v with{CanApply=false,Error=reason,Phase="Проверить результат"});
    }
    private PlcPermit? _lastPrintedPermit;
    public MarkerId Id=>options.Id;
    public void ValidateTemplate(UnitData unit) {
        if(renderer is IPrintTemplateValidator validator)validator.ValidateTemplate(unit,Id);
    }
    public bool TryQueue(MarkerAction action,string requestKey,UnitData? unit,out Task completion,bool lineOwned=false,Guid? failedJob=null,CancellationToken preparationToken=default,Action? verifyApply=null) {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion=result.Task;
        if(!lineOwned&&action is (MarkerAction.PrintOnly or MarkerAction.PrintAndApply)&&state.Batches?.AdmissionReason(state.Snapshot().Product) is not null)return false;
        var permit=state.RequirePlc(options.ApplicatorPlcId);
        if(Interlocked.CompareExchange(ref _reserved,1,0)!=0) return false;
        if(!state.TryReserveMarker(Id,lineOwned,requiresMarking:action!=MarkerAction.Reset,continuePrepared:action==MarkerAction.ApplyLast)){Interlocked.Exchange(ref _reserved,0);return false;}
        if(_queue.Writer.TryWrite(new(action,requestKey,unit,permit,result,failedJob,preparationToken,lineOwned,verifyApply)))return true;
        Interlocked.Exchange(ref _reserved,0);
        state.Marker(Id,v=>v with {Busy=false});
        return false;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            while(!stoppingToken.IsCancellationRequested) {
                await CheckPendingAsync(stoppingToken);
                if(!_queue.Reader.TryRead(out var work)){await Task.Delay(50,stoppingToken);continue;}
                using var operation=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,work.PreparationToken);
                Exception? failure=null;
                bool canceled=false;
                try { await ProcessAsync(work,operation.Token); }
                catch(OperationCanceledException) when(work.PreparationToken.IsCancellationRequested) {
                    canceled=true;
                }
                catch(Exception ex) {
                    if(ex is not ApplicationRecoveryRequiredException)state.HoldAutomatic(Id,ex.Message);
                    state.Marker(Id,v=>v with {Phase="Ошибка",Error=ex.Message});
                    state.LogApplicatorWork(Id,Zone,ex.Message,"Ошибка");
                    failure=ex;
                } finally {
                    state.Marker(Id,v=>v with {Busy=false});
                    Interlocked.Exchange(ref _reserved,0);
                }
                if(canceled)work.Completion.TrySetCanceled(work.PreparationToken);
                else if(failure is not null)work.Completion.TrySetException(failure);
                else work.Completion.TrySetResult();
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
            state.HoldForApplicationRecovery(Id);
            state.Marker(Id,v=>v with {CanApply=false,Phase="Проверить результат",Printer="Проверить результат",Error=ex.Message});
            state.LogApplicatorWork(Id,Zone,"Потерян контроль ПЛК после печати; автоматическое нанесение запрещено.","Проверить результат");
        }
    }
    private async Task ProcessAsync(MarkerWork work,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        var permit=state.RequirePlc(options.ApplicatorPlcId,work.Permit.Generation,work.Permit.Frame.RunEpoch);
        if(work.Action==MarkerAction.Reset) {
            Phase("Сброс","Ожидание");
            Interlocked.Exchange(ref _pendingInvalidation,null);
            // Reset has no production job. S7 still requires a nonzero command argument.
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Reset,1),ct,permit);
            await WaitResetAsync(permit,ct,requireSafeHome:permit.Frame.Cycle==ApplicatorStep.AwaitingApply||permit.Frame.LabelPresent);
            if(_lastPrinted is {} discarded) {
                await repository.SetJobStageAsync(discarded.Id,JobStage.Failed,"Сброс: этикетка снята с задания.",ct);
                _lastPrinted=null;_lastPrintedPermit=null;_lastPrintedForManualApply=false;
            }
            state.Marker(Id,v=>v with {Phase="Ожидание",Printer="Готов",Error=null,CanApply=false,ManualLabelReady=false});
            state.ResetCycleHold(Id);
            state.LogApplicatorWork(Id,Zone,"Сброс выполнен.","Готово",showInMainJournal:false);
            return;
        }
        if(work.Action==MarkerAction.RetryApplication) {
            if(recovery is null||work.FailedJob is null)throw new InvalidOperationException("Нет сохранённого задания повтора.");
            await ResetForApplicationRetryAsync(permit,ct);
            var retry=await recovery.CreateApplicationRetryAsync(work.FailedJob.Value,ct);
            await PrepareRetryAsync(retry,permit,ct);await ApplyAsync(retry,permit,ct);
            state.FinishApplicationRecovery(Id);return;
        }
        if(work.Action==MarkerAction.ApplyLast) {
            var pending=_lastPrinted??throw new InvalidOperationException("Нет подтверждённого отпечатка для нанесения.");
            if(work.LineOwned==_lastPrintedForManualApply)
                throw new InvalidOperationException("Этикетка подготовлена для другого режима.");
            await ApplyAsync(pending,_lastPrintedPermit??throw new IOException("Нет разрешения текущего запуска ПЛК."),ct,work.VerifyApply);
            return;
        }
        await PrintNewAsync(work,permit,ct);
    }
    private async Task PrintNewAsync(MarkerWork work,PlcPermit permit,CancellationToken ct) {
        if(_lastPrinted is not null) throw new InvalidOperationException("Предыдущий отпечаток ещё не нанесён.");
        var unit=work.Unit??throw new InvalidOperationException("Нет данных продукта.");
        if(unit.Kind!=(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Неверный тип изделия для маркиратора.");
        if(unit.LabelFields is {} fields && fields.TryGetValue("QREnabled",out var enabled) &&
            (enabled=="1" || string.Equals(enabled,"true",StringComparison.OrdinalIgnoreCase)) &&
            (!fields.TryGetValue("УникКод",out var qr) || string.IsNullOrWhiteSpace(qr)))
            throw new InvalidDataException("Для этого продукта обязателен QR. Алгоритм генерации не настроен; печать запрещена.");
        if(unit.LabelFields is {} labelFields&&labelFields.TryGetValue("УникКод",out var code)&&!string.IsNullOrWhiteSpace(code))QrRules.Validate(code);
        var frame=permit.Frame;
        if(frame.LabelPresent)throw new InvalidOperationException("Этикетка на подушке перед печатью");
        if(frame.Fault)throw new PlcFaultException(options.ApplicatorPlcId,frame.FaultCode);
        if(frame.Cycle!=ApplicatorStep.Idle)throw new InvalidOperationException("Аппликатор занят.");
        var job=await repository.GetOrCreateJobAsync(work.RequestKey,Id,unit,ct);
        if(job.Stage==JobStage.Applied)return;
        if(job.Stage!=JobStage.Queued)throw new InvalidOperationException("Проверьте результат предыдущей печати.");
        bool possiblyPrinted=false,dispatchStarted=false;
        try {
            Phase("Подготовка","Подготовка");
            var bytes=await _preparation.PrepareAsync(job,permit,"Датчики аппликатора изменились до печати.",ct);
            Phase("Печать","Печатает");
            dispatchStarted=true;
            await printer.SendAsync(new(job,bytes),ct);
            possiblyPrinted=true;
            Phase("Ожидание этикетки","Данные переданы");
            await _preparation.WaitForLabelAsync(job,permit,ct);
            var printed=await RememberPrintedAsync(job,permit,ct);
            _lastPrintedForManualApply=work.Action==MarkerAction.PrintOnly&&!work.LineOwned;
            state.Marker(Id,v=>v with {Phase="Ожидание запроса",Printer="Готов",CanApply=true,ManualLabelReady=_lastPrintedForManualApply,Error=null});
            state.LogApplicatorWork(Id,Zone,unit.Number+" — этикетка готова.","Подготовлено",showInMainJournal:false);
            if(work.Action==MarkerAction.PrintAndApply)await ApplyAsync(printed,permit,ct);
        } catch(Exception ex) {
            if(ex is PrintDeliveryException delivery)possiblyPrinted=delivery.PossiblyDelivered;
            else if(ex is OperationCanceledException&&dispatchStarted)possiblyPrinted=true;
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try {await repository.SetJobStageAsync(job.Id,possiblyPrinted?JobStage.Uncertain:JobStage.Failed,ex.Message,save.Token);}
            catch(Exception) {state.SetDatabase(false);}
            if(possiblyPrinted){_lastPrinted=null;_lastPrintedPermit=null;state.Marker(Id,v=>v with {CanApply=false,Printer="Проверить результат"});}
            throw;
        }
    }
    private async Task WaitResetAsync(PlcPermit permit,CancellationToken ct,bool requireSafeHome=true) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.PrepareAckTimeoutMs);
        while(true) {
            ct.ThrowIfCancellationRequested();
            var f=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(!f.Fault&&f.Cycle==ApplicatorStep.Idle&&
                (!requireSafeHome||f.Ready&&f.HomePosition&&!f.LabelPresent&&!f.PadContact&&!f.LowerPosition))return;
            if(timeout.IsCancellationRequested)throw new TimeoutException(f.LabelPresent?
                "Этикетка на подушке перед печатью":"Аппликатор не вернулся в исходное состояние.");
            await Task.Delay(50,ct);
        }
    }
    private void Phase(string phase,string printerState)=>state.Marker(Id,v=>v with {Phase=phase,Printer=printerState,Error=null});
    private async Task ApplyAsync(PrintJob job,PlcPermit permit,CancellationToken ct,Action? verifyApply=null) {
        try {await ApplyOnceAsync(job,permit,ct,verifyApply);}
        catch(Exception ex) when(recovery is not null) {
            state.HoldForApplicationRecovery(Id);
            using var read=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(read.Token));
            throw new ApplicationRecoveryRequiredException("Ошибка автоматического цикла. Этикетка наклеена?",ex);
        }
    }
    private async Task ResetForApplicationRetryAsync(PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.ApplicatorCycle.ReturnTimeoutMs);
        while(true) {
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(frame.HomePosition&&!frame.PadContact&&!frame.LowerPosition&&!frame.LabelPresent) {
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
        if(!frame.Request||!frame.ApplyRequest||frame.ApplyRequestSequence!=frame.RequestSequence||frame.UnitNumber.ToString(line.NumberFormat)!=job.Unit.Number||frame.ProductCode.Trim()!=job.Unit.Product.Code.Trim())
            throw new IOException("Линия изменила запрос или изделие. Повтор запрещён.");
    }
    private async Task PrepareRetryAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            RequireRetryUnit(job);
            Phase("Повторная подготовка","Подготовка");
            var bytes=await _preparation.PrepareAsync(job,permit,"Датчики изменились до повторной печати.",ct);
            await printer.SendAsync(new(job,bytes),ct);
            await _preparation.WaitForLabelAsync(job,permit,ct);
            await RememberPrintedAsync(job,permit,ct);
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(3000);
            await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);throw;
        }
    }
    private async Task<PrintJob> RememberPrintedAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
        _lastPrinted=job with {Stage=JobStage.Printed};
        _lastPrintedPermit=permit;
        return _lastPrinted;
    }
    private async Task ApplyOnceAsync(PrintJob job,PlcPermit permit,CancellationToken ct,Action? verifyApply) {
        try {
            var frame=state.RequirePlc(options.ApplicatorPlcId,permit.Generation,permit.Frame.RunEpoch).Frame;
            if(frame.Fault || !frame.LabelReady || !frame.LabelPresent || !frame.HomePosition || frame.PadContact || frame.LowerPosition || frame.Cycle!=ApplicatorStep.AwaitingApply || frame.PrintedSequence!=job.Sequence)
                throw new InvalidOperationException("ПЛК не подтверждает готовность текущего отпечатка.");
            Phase("Нанесение","Готов");
            verifyApply?.Invoke();
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Apply,job.Sequence),ct,permit);
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.AppliedSequence==job.Sequence&&f.Cycle==ApplicatorStep.Idle&&f.HomePosition&&!f.LabelPresent,settings.ApplyTimeoutMs,ct,permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Applied,null,ct);
            _lastPrinted=null;_lastPrintedPermit=null;
            state.Marker(Id,v=>v with {Phase="Готов",Printer="Готов",CanApply=false,Error=null});
            state.LogApplicatorWork(Id,Zone,job.Unit.Number+" — нанесено.","Готово");
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try{await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);}catch(Exception){state.SetDatabase(false);}
            _lastPrinted=null;_lastPrintedPermit=null;
            state.HoldForApplicationRecovery(Id);
            state.Marker(Id,v=>v with {CanApply=false});
            throw;
        }
    }
}



public sealed class ApplicationRecoveryRequiredException(string message,Exception inner):IOException(message,inner);
