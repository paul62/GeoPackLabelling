using System.Globalization;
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
    private sealed record PreparedLabel(PrintJob Job,PlcPermit Permit,bool Manual);
    private volatile PreparedLabel? _prepared;
    private string? _pendingInvalidation;
    public void InvalidatePending(string reason) {
        if(_prepared is null)return;
        Interlocked.Exchange(ref _pendingInvalidation,reason);
        state.Marker(Id,v=>v with{CanApply=false,ManualLabelReady=false,Error=reason,Phase="Ошибка"});
    }
    public MarkerId Id=>options.Id;
    public void ValidateTemplate(UnitData unit) {
        if(renderer is IPrintTemplateValidator validator)validator.ValidateTemplate(unit,Id);
    }
    public async Task PrintWithoutApplicatorAsync(string requestKey,UnitData unit,CancellationToken ct) {
        state.RequireOperatorInterface();
        state.RequirePrinter(Id,standalonePrint:true);
        if(!state.TryReserveMarker(Id,requiresMarking:false))throw new InvalidOperationException("Маркиратор занят.");
        try {
            var job=await repository.GetOrCreateJobAsync(requestKey,Id,unit,ct);
            if(job.Stage!=JobStage.Queued)throw new InvalidOperationException("Проверьте результат предыдущей печати.");
            state.SetUnit(job.Unit);
            var bytes=await renderer.RenderAsync(job,ct);
            await printer.SendAsync(state.PrintPayloadFor(job,bytes),ct);
        } finally {state.Marker(Id,v=>v with{Busy=false});}
    }
    public bool TryQueue(MarkerAction action,string requestKey,UnitData? unit,out Task completion,bool lineOwned=false,Guid? failedJob=null,CancellationToken preparationToken=default,Action? verifyApply=null) {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion=result.Task;
        if(action is not (MarkerAction.Reset or MarkerAction.ApplyLast))state.RequireOperatorInterface();
        if(!lineOwned&&action is (MarkerAction.PrintOnly or MarkerAction.PrintAndApply)&&state.Batches?.AdmissionReason(state.Snapshot().Product) is not null)return false;
        if(action!=MarkerAction.Reset)state.RequirePrinter(Id);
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
                await CheckPendingAsync();
                if(!_queue.Reader.TryRead(out var work)){await Task.Delay(50,stoppingToken);continue;}
                using var operation=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,work.PreparationToken);
                Exception? failure=null;
                bool canceled=false;
                try { await ProcessAsync(work,operation.Token); }
                catch(OperationCanceledException) when(work.PreparationToken.IsCancellationRequested) {
                    canceled=true;
                }
                catch(Exception ex) {
                    if(ex is not ApplicationOutcomeUnknownException)state.HoldAutomatic(Id,ex.Message);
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
    private async Task CheckPendingAsync() {
        var invalidation=Interlocked.Exchange(ref _pendingInvalidation,null);
        if(_prepared is not {} label)return;
        try{
            if(invalidation is not null)throw new IOException(invalidation);
            RequirePrepared(label);
        }
        catch(IOException ex) {
            await FailApplicationAsync(label.Job,ex,possiblyApplied:false);
            state.HoldAutomatic(Id,ex.Message);
            state.Marker(Id,v=>v with {Phase="Ошибка",Error=ex.Message});
            state.LogApplicatorWork(Id,Zone,ex.Message,"Ошибка");
        }
    }
    internal void RequireLineLabel(string requestKey) {
        if(_prepared is not {Manual:false} label||label.Job.RequestKey!=requestKey)
            throw new IOException("Нет этикетки для текущего задания.");
        RequirePrepared(label);
    }
    private void RequirePrepared(PreparedLabel label) {
        var frame=state.RequirePlc(options.ApplicatorPlcId,label.Permit.Generation,label.Permit.Frame.RunEpoch).Frame;
        if(frame.Fault)throw new PlcFaultException(options.ApplicatorPlcId,frame.FaultCode);
        if(!frame.LabelReady||frame.PrintedSequence!=label.Job.Sequence)
            throw new IOException("ПЛК не подтверждает этикетку для текущего задания.");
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
            if(_prepared is {} discarded) {
                await repository.SetJobStageAsync(discarded.Job.Id,JobStage.Failed,"Сброс: этикетка снята с задания.",ct);
                _prepared=null;
            }
            state.Marker(Id,v=>v with {Phase="Ожидание",Printer="Готов",Error=null,CanApply=false,ManualLabelReady=false});
            state.ResetCycleHold(Id);
            state.LogApplicatorWork(Id,Zone,"Сброс выполнен.","Готово",showInMainJournal:false);
            return;
        }
        if(work.Action==MarkerAction.RetryApplication) {
            if(recovery is null||work.FailedJob is null)throw new InvalidOperationException("Нет сохранённого задания повтора.");
            state.RequirePrinter(Id);
            await ResetForApplicationRetryAsync(permit,ct);
            var retry=await recovery.CreateApplicationRetryAsync(work.FailedJob.Value,ct);
            var prepared=await PrepareRetryAsync(retry,permit,ct);
            await ApplyAsync(prepared,ct,verifyApply:()=>RequireRetryUnit(retry));
            state.FinishApplicationRecovery(Id);return;
        }
        if(work.Action==MarkerAction.ApplyLast) {
            var pending=_prepared??throw new InvalidOperationException("Нет подтверждённого отпечатка для нанесения.");
            if(work.LineOwned==pending.Manual||work.LineOwned&&work.RequestKey!=pending.Job.RequestKey)
                throw new InvalidOperationException("Этикетка подготовлена для другого режима.");
            await ApplyAsync(pending,ct,work.VerifyApply);
            return;
        }
        await PrintNewAsync(work,permit,ct);
    }
    private async Task PrintNewAsync(MarkerWork work,PlcPermit permit,CancellationToken ct) {
        if(_prepared is not null) throw new InvalidOperationException("Предыдущий отпечаток ещё не нанесён.");
        var unit=work.Unit??throw new InvalidOperationException("Нет данных продукта.");
        if(unit.Kind!=(Id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Неверный тип изделия для маркиратора.");
        if(unit.LabelFields is {} fields && fields.TryGetValue("QREnabled",out var enabled) &&
            (enabled=="1" || string.Equals(enabled,"true",StringComparison.OrdinalIgnoreCase)) &&
            (!fields.TryGetValue("УникКод",out var qr) || string.IsNullOrWhiteSpace(qr)))
            throw new InvalidDataException("Для этого продукта обязателен QR. Алгоритм генерации не настроен; печать запрещена.");
        if(unit.LabelFields is {} labelFields&&labelFields.TryGetValue("УникКод",out var code)&&!string.IsNullOrWhiteSpace(code))QrRules.Validate(code);
        state.RequirePrinter(Id);
        var job=await repository.GetOrCreateJobAsync(work.RequestKey,Id,unit,ct);
        if(job.Stage==JobStage.Applied)return;
        if(job.Stage!=JobStage.Queued)throw new InvalidOperationException("Проверьте результат предыдущей печати.");
        bool possiblyPrinted=false,dispatchStarted=false;
        PreparedLabel printed;
        try {
            if(!work.LineOwned)state.SetUnit(job.Unit);
            Phase("Подготовка","Подготовка");
            var bytes=await _preparation.PrepareAsync(job,permit,ct);
            state.RequirePrinter(Id);
            Phase("Печать","Печатает");
            dispatchStarted=true;
            await printer.SendAsync(state.PrintPayloadFor(job,bytes),ct);
            possiblyPrinted=true;
            Phase("Ожидание этикетки","Данные переданы");
            await _preparation.WaitForLabelAsync(job,permit,ct);
            printed=await RememberPrintedAsync(job,permit,work.Action==MarkerAction.PrintOnly&&!work.LineOwned,ct);
            state.Marker(Id,v=>v with {Phase="Ожидание запроса",Printer="Готов",CanApply=true,ManualLabelReady=printed.Manual,Error=null});
            state.LogApplicatorWork(Id,Zone,unit.Number+" — этикетка готова.","Подготовлено",showInMainJournal:false);
        } catch(Exception ex) {
            if(ex is PrintDeliveryException delivery)possiblyPrinted=delivery.PossiblyDelivered;
            else if(ex is OperationCanceledException&&dispatchStarted)possiblyPrinted=true;
            using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try {await repository.SetJobStageAsync(job.Id,possiblyPrinted?JobStage.Uncertain:JobStage.Failed,ex.Message,save.Token);}
            catch(Exception) {state.SetDatabase(false);}
            if(possiblyPrinted){_prepared=null;state.Marker(Id,v=>v with {CanApply=false,ManualLabelReady=false,Printer="Проверить результат"});}
            throw;
        }
        if(work.Action==MarkerAction.PrintAndApply)await ApplyAsync(printed,ct,work.VerifyApply);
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
        var applicationRequest=job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey)??original;
        var sequence=Id==MarkerId.Roll?frame.ApplyRequestSequence:frame.RequestSequence;
        if(!applicationRequest.StartsWith("manual/",StringComparison.Ordinal)&&applicationRequest!=$"{line.Id}/{line.SequenceEpoch}/{sequence}")
            throw new IOException("Изменился запрос линии. Повтор прежнего задания запрещён.");
        if(!frame.ApplyRequest||sequence==0||Id!=MarkerId.Roll&&(!frame.Request||frame.ApplyRequestSequence!=sequence)||
            frame.UnitNumber.ToString(line.NumberFormat,CultureInfo.InvariantCulture)!=job.Unit.Number||frame.ProductCode.Trim()!=job.Unit.Product.Code.Trim())
            throw new IOException("Линия изменила запрос или изделие. Повтор запрещён.");
    }
    private async Task<PreparedLabel> PrepareRetryAsync(PrintJob job,PlcPermit permit,CancellationToken ct) {
        try {
            RequireRetryUnit(job);
            state.RequirePrinter(Id);
            Phase("Повторная подготовка","Подготовка");
            var bytes=await _preparation.PrepareAsync(job,permit,ct);
            state.RequirePrinter(Id);
            await printer.SendAsync(state.PrintPayloadFor(job,bytes),ct);
            await _preparation.WaitForLabelAsync(job,permit,ct);
            return await RememberPrintedAsync(job,permit,manual:false,ct);
        } catch(Exception ex) {
            using var save=new CancellationTokenSource(3000);
            await repository.SetJobStageAsync(job.Id,JobStage.Uncertain,ex.Message,save.Token);throw;
        }
    }
    private async Task<PreparedLabel> RememberPrintedAsync(PrintJob job,PlcPermit permit,bool manual,CancellationToken ct) {
        await repository.SetJobStageAsync(job.Id,JobStage.Printed,null,ct);
        var prepared=new PreparedLabel(job,permit,manual);
        _prepared=prepared;
        return prepared;
    }
    private async Task ApplyAsync(PreparedLabel label,CancellationToken ct,Action? verifyApply=null) {
        var job=label.Job;
        const int pending=0, committing=1, closed=2;
        int commit=pending;
        try {
            RequirePrepared(label);
            verifyApply?.Invoke();
            Phase("Нанесение","Готов");
            await bus.WriteAsync(options.ApplicatorPlcId,new(PlcCommandCode.Apply,job.Sequence),ct,label.Permit,beforeCommit:()=>{
                // Cancellation can finish the caller before a queued write reaches the transport.
                state.RequirePrinter(Id);
                verifyApply?.Invoke();
                if(Interlocked.CompareExchange(ref commit,committing,pending)!=pending)
                    throw new OperationCanceledException(ct);
            });
            await bus.WaitAsync(options.ApplicatorPlcId,f=>f.AppliedSequence==job.Sequence,settings.ApplyTimeoutMs,ct,label.Permit);
            await repository.SetJobStageAsync(job.Id,JobStage.Applied,null,ct);
            _prepared=null;
            if(job.Unit.LabelFields?.ContainsKey(ManualArticles.LineRequestKey)==true)state.ResetCycleHold(Id);
            state.Marker(Id,v=>v with {Phase="Готов",Printer="Готов",CanApply=false,ManualLabelReady=false,Error=null});
            state.LogApplicatorWork(Id,Zone,job.Unit.Number+" — нанесено.","Готово");
        } catch(Exception ex) {
            bool possiblyApplied=Interlocked.Exchange(ref commit,closed)==committing;
            await FailApplicationAsync(job,ex,possiblyApplied);
            if(!possiblyApplied)throw;
            state.HoldForApplicationRecovery(Id);
            if(recovery is not null) {
                using var read=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try {state.RollRecoveries(await recovery.ReadRollRecoveriesAsync(read.Token));}
                catch(Exception){state.SetDatabase(false);}
                throw new ApplicationRecoveryRequiredException("Ошибка автоматического цикла. Этикетка наклеена?",ex);
            }
            throw new ApplicationOutcomeUnknownException(ex.Message,ex);
        }
    }
    private async Task FailApplicationAsync(PrintJob job,Exception error,bool possiblyApplied) {
        // A retry can still belong to an unresolved application from an earlier attempt.
        var stage=possiblyApplied||job.RetryRoot is not null?JobStage.Uncertain:JobStage.Failed;
        using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try {await repository.SetJobStageAsync(job.Id,stage,error.Message,save.Token);}
        catch(Exception){state.SetDatabase(false);}
        _prepared=null;
        state.Marker(Id,v=>v with {CanApply=false,ManualLabelReady=false});
    }
}



public class ApplicationOutcomeUnknownException(string message,Exception inner):IOException(message,inner);
public sealed class ApplicationRecoveryRequiredException(string message,Exception inner):ApplicationOutcomeUnknownException(message,inner);
internal sealed class PrinterUnavailableException(string message):IOException(message);
