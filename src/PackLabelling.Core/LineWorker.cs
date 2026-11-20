using System.Globalization;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class LineWorker(PlcOptions options,EquipmentOptions settings,RuntimeState state,IProductionRepository repository,
    IEnumerable<MarkerWorker> allMarkers,PlcBus bus) : BackgroundService {
    private MarkerId Marker=>PlcAreas.Marker(options.Role);
    private readonly MarkerWorker[] _markers=allMarkers.Where(m=>m.Id==PlcAreas.Marker(options.Role)).ToArray();
    private readonly HashSet<string> _reported=new();
    private (PlcFrame Request,long Since)? _applyPreparation;
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                var frame=state.Frame(options.Id);
                if(frame is not {Request:true,ApplyRequest:true,Fault:false}||_applyPreparation is {} waiting&&!SameRequest(waiting.Request,frame))
                    _applyPreparation=null;
                if(state.Snapshot().DatabaseConnected&&frame is {Request:true,RequestSequence:>0}) {
                    string key=$"{options.Id}/{options.SequenceEpoch}/{frame.RequestSequence}";
                    try { await HandleRequestAsync(key,frame,ct); }
                    catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                    catch(ReferenceDataUnavailableException ex) {
                        if(_reported.Add(key))state.Log(options.Id,ex.Message,"Ожидание данных");
                        await Task.Delay(500,ct);
                    }
                    catch(Exception ex) {
                        if(_reported.Add(key))state.Log(options.Id,ex.Message,"Ошибка");
                        state.SetDatabase(false);
                        await Task.Delay(1000,ct);
                    }
                }
                await Task.Delay(100,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
    private async Task HandleRequestAsync(string key,PlcFrame frame,CancellationToken ct) {
        var kind=options.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        if(!SameRequest(frame,permit.Frame))return;
        var request=await repository.AcceptRequestAsync(key,ct);
        if(frame.Fault&&request.Stage!=RequestStage.Queued)return;
        if(request.Stage==RequestStage.Completed) {
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);return;
        }
        if(request.Stage==RequestStage.Faulted) {
            await SendRejectAsync(frame,permit,ct);return;
        }
        if(request.Stage!=RequestStage.Queued) {
            if(_reported.Add(key))state.Log(options.Id,"Запрос требует проверки результата; автоматический пропуск и повтор запрещены: "+key,"Проверить результат");return;
        }
        if(!state.MarkingEnabled(Marker)) {
            if(frame.Fault)return;
            _applyPreparation=null;
            using var bypass=state.TryBeginLine(kind,Marker,bypass:true);if(bypass is null)return;
            var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
            if(!SameRequest(frame,current))return;
            await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            if(_reported.Add(key))state.Log(options.Id,"Пропущено: маркировка отключена. Запрос "+frame.RequestSequence+", изделие "+frame.UnitNumber+".","Без маркировки");
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);return;
        }
        if(repository is ArticleProductionRepository articles)await articles.TryRestoreConfirmedProductAsync(frame.ProductCode.Trim(),ct);
        var product=state.Snapshot().Product;
        if(repository is ArticleProductionRepository&&!ArticleProductionRepository.ValidEkn(frame.ProductCode.Trim())) {
            if(!frame.Fault&&ApplyPreparationExpired(frame))await RejectUnpreparedAsync(key,frame,permit,ct);
            return;
        }
        if(frame.ProductCode.Trim()!=product.Code.Trim()) {
            _applyPreparation=null;
            state.RequireBatchChange(options.Id,kind,frame.RequestSequence,frame.ProductCode.Trim());
            return;
        }
        UnitData? frozen=options.Role==PlcRole.PalletSide2Line?await repository.ReadFrozenPalletAsync(frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture),product.Code,ct):null;
        if(frozen is not null&&(frozen.Product.Batch!=product.Batch||frozen.Product.BatchDate!=product.BatchDate))frozen=null;
        // The second side finishes the already admitted pallet with its frozen batch,
        // even when the shift boundary occurs between its two applicators.
        if(frozen is null&&state.Batches is {} batches&&(batches.AdmissionReason(product) is not null||state.AwaitingStartupConfirmation(Marker))) {
            _applyPreparation=null;
            state.RequireBatchChange(options.Id,kind,frame.RequestSequence,frame.ProductCode.Trim());
            return;
        }
        if(frame.Fault)return;
        if(state.EquipmentIssue(Marker) is {} equipmentIssue) {
            state.ReportLineFailure(options.Id,frame.RequestSequence,equipmentIssue);
            return;
        }
        if(!state.AutomaticEnabled(Marker,frozenContinuation:frozen is not null))return;
        await ProcessAsync(key,frame,ct,frozen);
    }
    private async Task ProcessAsync(string key,PlcFrame frame,CancellationToken ct,UnitData? frozen=null) {
        var kind=options.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet;
        using var operation=state.TryBeginLine(kind,Marker,automatic:true,frozenContinuation:frozen is not null);
        if(operation is null)return;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        if(!SameRequest(frame,permit.Frame))return;
        if(!string.Equals(permit.Frame.ProductCode.Trim(),state.Snapshot().Product.Code.Trim(),StringComparison.Ordinal)) {
            state.RequireBatchChange(options.Id,kind,frame.RequestSequence,permit.Frame.ProductCode.Trim());return;
        }
        var request=await repository.AcceptRequestAsync(key,ct);
        if(request.Stage==RequestStage.Completed) {
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);
            return;
        }
        if(request.Stage!=RequestStage.Queued) {
            if(_reported.Add(key))state.Log(options.Id,"Задание уже обработано или требует проверки: "+key,"Заблокировано");
            return;
        }
        if(_markers.Length==0) {
            await RejectQueuedAsync(key,frame,permit,"Маркиратор не настроен.",ct);
            return;
        }
        string number=frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture);
        if(frozen is null&&Marker==MarkerId.PalletSide2&&state.MarkingEnabled(MarkerId.PalletSide1))
            throw new ReferenceDataUnavailableException("Первая сторона этого поддона ещё не подтверждена.");
        var unit=frozen??await repository.GetUnitAsync(kind,number,ct);
        if(unit.Product.Code!=state.Snapshot().Product.Code)throw new ReferenceDataUnavailableException("Код продукта изделия отличается от выбранного.");
        if(state.Batches is not null&&(unit.Product.Batch!=state.Snapshot().Product.Batch||unit.Product.BatchDate!=state.Snapshot().Product.BatchDate))throw new ReferenceDataUnavailableException("Первая сторона этого поддона относится к другой партии.");
        var current=state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch).Frame;
        if(!SameRequest(frame,current))return;
        try {
            foreach(var marker in _markers)marker.ValidateTemplate(unit);
        } catch(Exception ex) when(ex is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException) {
            _applyPreparation=null;
            state.ReportLineFailure(options.Id,frame.RequestSequence,ex.Message);
            return;
        }
        if(ApplyPreparationExpired(current)) {
            await RejectUnpreparedAsync(key,frame,permit,ct);
            return;
        }
        if(!await repository.TryStartRequestAsync(key,ct))return;
        state.ClearLineFailure(options.Id);
        bool applying=false,completed=false;
        try {
            state.SetUnit(unit);
            state.Log(kind==UnitKind.Roll?"Рулон":"Поддон",number+" — запрос маркировки от ПЛК.","Принято");
            using var preparationStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var tasks=new List<Task>();
            foreach(var marker in _markers) {
                try {
                    if(marker.TryQueue(MarkerAction.PrintOnly,key,unit,out var done,lineOwned:true,preparationToken:preparationStop.Token))tasks.Add(done);
                    else tasks.Add(Task.FromException(new InvalidOperationException($"Маркиратор {marker.Id} занят.")));
                } catch(Exception ex){tasks.Add(Task.FromException(ex));}
            }
            var preparation=Task.WhenAll(tasks);
            try {
                if(Marker==MarkerId.Roll)await WaitForPreparationAsync(preparation,frame,permit,ct);
                else await preparation;
            } catch {
                preparationStop.Cancel();
                try {await preparation;}catch(Exception) { /* The line retains the original failure. */ }
                throw;
            }
            _applyPreparation=null;
            RequireAllPrepared();
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Prepared,frame.RequestSequence,frame.RequestSequence),ct,permit);
            state.Log(kind==UnitKind.Roll?"Рулон":"Поддон",number+" — подготовлено. Ожидание запроса наклеивания.","Подготовлено");
            await WaitForApplyAsync(frame,permit,ct);
            applying=true;
            tasks.Clear();
            foreach(var marker in _markers) {
                try {
                    if(marker.TryQueue(MarkerAction.ApplyLast,key,unit,out var applied,lineOwned:true))tasks.Add(applied);
                    else tasks.Add(Task.FromException(new InvalidOperationException($"Маркиратор {marker.Id} занят перед нанесением.")));
                } catch(Exception ex){tasks.Add(Task.FromException(ex));}
            }
            await Task.WhenAll(tasks);
            await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            completed=true;
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);
        } catch(Exception ex) {
            _applyPreparation=null;
            if(ex is not ApplicationRecoveryRequiredException)state.HoldAutomatic(Marker,ex.Message);
            if(ex is LabelPreparationTimeoutException)state.LogApplicatorWork(Marker,"Рулон",ex.Message,"Ошибка");
            if(!completed) {
                state.ReportLineFailure(options.Id,frame.RequestSequence,ex.Message);
                foreach(var marker in _markers)marker.InvalidatePending("Цикл линии прерван: "+ex.Message);
                using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try {await repository.SetRequestStageAsync(key,applying?RequestStage.Uncertain:RequestStage.Faulted,save.Token);}catch(Exception){state.SetDatabase(false);}
                try {if(ex is not ApplicationRecoveryRequiredException)await SendRejectAsync(frame,permit,save.Token);}catch(Exception){ }
            }
            if(_reported.Add(key)||ex is LabelPreparationTimeoutException)state.Log(options.Id,ex.Message,completed?"Ожидание подтверждения линии":"Проверить результат");
        }
    }
    private static bool SameRequest(PlcFrame expected,PlcFrame current)=>
        current.Request&&current.RunEpoch==expected.RunEpoch&&current.RequestSequence==expected.RequestSequence&&
        current.UnitNumber==expected.UnitNumber&&string.Equals(current.ProductCode.Trim(),expected.ProductCode.Trim(),StringComparison.Ordinal);

    private bool ApplyPreparationExpired(PlcFrame frame) {
        if(Marker!=MarkerId.Roll)return false;
        if(!frame.ApplyRequest||frame.ApplyRequestSequence!=frame.RequestSequence) {
            _applyPreparation=null;
            return false;
        }
        if(_applyPreparation is not {} waiting||!SameRequest(waiting.Request,frame)) {
            _applyPreparation=(frame,state.Clock.GetTimestamp());
            return false;
        }
        return state.Clock.GetElapsedTime(waiting.Since)>=TimeSpan.FromMilliseconds(settings.ApplyTimeoutMs);
    }

    private string LabelTimeoutMessage(PlcFrame frame)=>
        $"Намотчик · рулон {frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture)}: нет готовой этикетки для нанесения.";

    private async Task WaitForPreparationAsync(Task preparation,PlcFrame request,PlcPermit permit,CancellationToken ct) {
        while(!preparation.IsCompleted) {
            ct.ThrowIfCancellationRequested();
            var current=state.RequirePlc(options.Id,permit.Generation,request.RunEpoch).Frame;
            if(current.Fault)throw new PlcFaultException(options.Id,current.FaultCode);
            if(!SameRequest(request,current))throw new IOException("Линия изменила изделие во время подготовки этикетки.");
            if(ApplyPreparationExpired(current))throw new LabelPreparationTimeoutException(LabelTimeoutMessage(request));
            await Task.WhenAny(preparation,Task.Delay(50,ct));
        }
        await preparation;
    }

    private async Task RejectUnpreparedAsync(string key,PlcFrame frame,PlcPermit permit,CancellationToken ct) {
        var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
        if(current.Fault||!SameRequest(frame,current)||!ApplyPreparationExpired(current)||!state.MarkingEnabled(Marker))return;
        await RejectQueuedAsync(key,frame,permit,LabelTimeoutMessage(frame),ct,hold:true);
    }

    private async Task RejectQueuedAsync(string key,PlcFrame frame,PlcPermit permit,string message,CancellationToken ct,bool hold=false) {
        var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
        if(current.Fault||!SameRequest(frame,current)||!await repository.TryStartRequestAsync(key,ct))return;
        await repository.SetRequestStageAsync(key,RequestStage.Faulted,ct);
        state.ReportLineFailure(options.Id,frame.RequestSequence,message);
        if(hold) {
            state.HoldAutomatic(Marker,message);
            state.Marker(Marker,v=>!v.Busy&&!v.CanApply?v with{Phase="Ошибка",Error=message}:v);
        }
        state.Log(options.Id,message,"Ошибка");
        state.LogApplicatorWork(Marker,Marker==MarkerId.Roll?"Рулон":"Поддон",message,"Ошибка");
        _applyPreparation=null;
        await SendRejectAsync(frame,permit,ct);
    }

    private async Task SendRejectAsync(PlcFrame frame,PlcPermit permit,CancellationToken ct) {
        try {
            var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
            if(SameRequest(frame,current))
                await bus.WriteAsync(options.Id,new(PlcCommandCode.Reject,frame.RequestSequence,frame.RequestSequence),ct,permit);
        } catch(Exception ex) when(ex is IOException or TimeoutException) {
            // The terminal request state is retained to deliver the rejection when the line reconnects.
        }
    }

    private sealed class LabelPreparationTimeoutException(string message):TimeoutException(message);

    private async Task WaitForApplyAsync(PlcFrame prepared,PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.ApplyRequestTimeoutMs);
        try {
            while(true) {
                var line=state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch).Frame;
                if(line.Fault)throw new PlcFaultException(options.Id,line.FaultCode);
                if(!SameRequest(prepared,line))
                    throw new IOException("Линия изменила изделие до окончания цикла маркировки.");
                RequireAllPrepared();
                if(line.ApplyRequest) {
                    if(line.ApplyRequestSequence!=prepared.RequestSequence)throw new IOException("Номер запроса наклеивания не соответствует подготовке.");
                    return;
                }
                await Task.Delay(50,timeout.Token);
            }
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException("Нет запроса наклеивания от линии.");}
    }
    private void RequireAllPrepared() {
        var snapshot=state.Snapshot();
        foreach(var marker in _markers) {
            var app=state.RequirePlc(settingsMarker(marker.Id).ApplicatorPlcId).Frame;
            if(app.Fault)throw new PlcFaultException(settingsMarker(marker.Id).ApplicatorPlcId,app.FaultCode);
            var view=snapshot.Markers.Single(m=>m.Id==marker.Id);
            if(!app.LabelPresent||!app.LabelReady||app.Cycle!=ApplicatorStep.AwaitingApply||!app.HomePosition||app.PadContact||app.LowerPosition||!view.CanApply||view.Error is not null)
                throw new IOException("Нет подтверждённой подготовленной этикетки: "+marker.Id);
        }
    }
    private MarkerOptions settingsMarker(MarkerId id)=>settings.Markers.Single(m=>m.Id==id);
}


