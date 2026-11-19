using System.Globalization;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class LineWorker(PlcOptions options,EquipmentOptions settings,RuntimeState state,IProductionRepository repository,
    IEnumerable<MarkerWorker> allMarkers,PlcBus bus) : BackgroundService {
    private MarkerId Marker=>PlcAreas.Marker(options.Role);
    private readonly MarkerWorker[] _markers=allMarkers.Where(m=>m.Id==PlcAreas.Marker(options.Role)).ToArray();
    private readonly HashSet<string> _reported=new();
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                var frame=state.Frame(options.Id);
                if(state.Snapshot().DatabaseConnected && frame is {Request:true,Ready:true,Fault:false,RequestSequence:>0}) {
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
        if(permit.Frame.RequestSequence!=frame.RequestSequence)return;
        var request=await repository.AcceptRequestAsync(key,ct);
        if(request.Stage==RequestStage.Completed) {
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);return;
        }
        if(request.Stage!=RequestStage.Queued) {
            if(_reported.Add(key))state.Log(options.Id,"Запрос требует проверки результата; автоматический пропуск и повтор запрещены: "+key,"Проверить результат");return;
        }
        if(!state.MarkingEnabled(Marker)) {
            using var bypass=state.TryBeginLine(kind,Marker,bypass:true);if(bypass is null)return;
            var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
            if(!current.Request||current.RequestSequence!=frame.RequestSequence||current.UnitNumber!=frame.UnitNumber||current.ProductCode!=frame.ProductCode)return;
            await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            if(_reported.Add(key))state.Log(options.Id,"Пропущено: маркировка отключена. Запрос "+frame.RequestSequence+", изделие "+frame.UnitNumber+".","Без маркировки");
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);return;
        }
        if(repository is ArticleProductionRepository articles)await articles.TryRestoreConfirmedProductAsync(frame.ProductCode.Trim(),ct);
        var product=state.Snapshot().Product;
        if(frame.ProductCode.Trim()!=product.Code.Trim()){state.RequireBatchChange(options.Id,kind,frame.RequestSequence,frame.ProductCode.Trim());return;}
        UnitData? frozen=options.Role==PlcRole.PalletSide2Line?await repository.ReadFrozenPalletAsync(frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture),product.Code,ct):null;
        if(frozen is not null&&(frozen.Product.Batch!=product.Batch||frozen.Product.BatchDate!=product.BatchDate))frozen=null;
        // The second side finishes the already admitted pallet with its frozen batch,
        // even when the shift boundary occurs between its two applicators.
        if(frozen is null&&state.Batches?.AdmissionReason(product) is not null){state.RequireBatchChange(options.Id,kind,frame.RequestSequence,frame.ProductCode.Trim());return;}
        if(!state.AutomaticEnabled(Marker,frozenContinuation:frozen is not null))return;
        await ProcessAsync(key,frame,ct,frozen);
    }
    private async Task ProcessAsync(string key,PlcFrame frame,CancellationToken ct,UnitData? frozen=null) {
        var kind=options.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet;
        using var operation=state.TryBeginLine(kind,Marker,automatic:true,frozenContinuation:frozen is not null);
        if(operation is null)return;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        if(permit.Frame.RequestSequence!=frame.RequestSequence)return;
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
        if(_markers.Any(m=>{
            var marker=settingsMarker(m.Id);
            var f=state.Frame(marker.ApplicatorPlcId);
            return f is null||f.Fault||!f.Ready||f.LabelReady;
        }))return;
        string number=frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture);
        if(frozen is null&&Marker==MarkerId.PalletSide2&&state.MarkingEnabled(MarkerId.PalletSide1))
            throw new ReferenceDataUnavailableException("Первая сторона этого поддона ещё не подтверждена.");
        var unit=frozen??await repository.GetUnitAsync(kind,number,ct);
        if(unit.Product.Code!=state.Snapshot().Product.Code)throw new ReferenceDataUnavailableException("Код продукта изделия отличается от выбранного.");
        if(state.Batches is not null&&(unit.Product.Batch!=state.Snapshot().Product.Batch||unit.Product.BatchDate!=state.Snapshot().Product.BatchDate))throw new ReferenceDataUnavailableException("Первая сторона этого поддона относится к другой партии.");
        state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch);
        if(!await repository.TryStartRequestAsync(key,ct))return;
        bool completed=false;
        try {
            state.SetUnit(unit);
            state.Log(kind==UnitKind.Roll?"Рулон":"Поддон",number+" — запрос маркировки от ПЛК.","Принято");
            var tasks=new List<Task>();
            foreach(var marker in _markers) {
                try {
                    if(marker.TryQueue(MarkerAction.PrintOnly,key,unit,out var done,lineOwned:true))tasks.Add(done);
                    else tasks.Add(Task.FromException(new InvalidOperationException($"Маркиратор {marker.Id} занят.")));
                } catch(Exception ex){tasks.Add(Task.FromException(ex));}
            }
            await Task.WhenAll(tasks);
            RequireAllPrepared();
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Prepared,frame.RequestSequence,frame.RequestSequence),ct,permit);
            state.Log(kind==UnitKind.Roll?"Рулон":"Поддон",number+" — подготовлено. Ожидание запроса наклеивания.","Подготовлено");
            await WaitForApplyAsync(frame,permit,ct);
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
            state.HoldAutomatic(Marker,"Цикл прерван. Проверьте результат и выключите/включите маркировку.");
            if(!completed) {
                foreach(var marker in _markers)marker.InvalidatePending("Цикл линии прерван: "+ex.Message);
                using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try {await repository.SetRequestStageAsync(key,RequestStage.Uncertain,save.Token);}catch(Exception){state.SetDatabase(false);}
                try {if(ex is not ApplicationRecoveryRequiredException)await bus.WriteAsync(options.Id,new(PlcCommandCode.Reject,frame.RequestSequence,frame.RequestSequence),save.Token,permit);}catch(Exception){ }
            }
            if(_reported.Add(key))state.Log(options.Id,ex.Message,completed?"Ожидание подтверждения линии":"Проверить результат");
        }
    }
    private async Task WaitForApplyAsync(PlcFrame prepared,PlcPermit permit,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.ApplyRequestTimeoutMs);
        try {
            while(true) {
                var line=state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch).Frame;
                if(line.Fault)throw new PlcFaultException(options.Id,line.FaultCode);
                if(!line.Request||line.RequestSequence!=prepared.RequestSequence||line.UnitNumber!=prepared.UnitNumber||line.ProductCode!=prepared.ProductCode)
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


