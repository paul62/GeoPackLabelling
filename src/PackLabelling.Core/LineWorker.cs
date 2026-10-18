using System.Globalization;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class LineWorker(PlcOptions options,EquipmentOptions settings,RuntimeState state,IProductionRepository repository,
    IEnumerable<MarkerWorker> allMarkers,PlcBus bus) : BackgroundService {
    private readonly MarkerWorker[] _markers=allMarkers.Where(m=>options.Role==PlcRole.RollLine?m.Id==MarkerId.Roll:m.Id!=MarkerId.Roll).ToArray();
    private readonly HashSet<string> _reported=new();
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                var frame=state.Frame(options.Id);
                if(state.Running && state.Snapshot().DatabaseConnected && frame is {Request:true,Ready:true,Fault:false,RequestSequence:>0}) {
                    string key=$"{options.Id}/{options.SequenceEpoch}/{frame.RequestSequence}";
                    try { await ProcessAsync(key,frame,ct); }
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
    private async Task ProcessAsync(string key,PlcFrame frame,CancellationToken ct) {
        var kind=options.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet;
        using var operation=state.TryBeginLine(kind);
        if(operation is null)return;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        if(permit.Frame.RequestSequence!=frame.RequestSequence)return;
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
        var unit=await repository.GetUnitAsync(kind,number,ct);
        if(unit.Product.Code!=state.Snapshot().Product.Code)throw new ReferenceDataUnavailableException("Код продукта изделия отличается от выбранного.");
        state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch);
        if(!await repository.TryStartRequestAsync(key,ct))return;
        bool completed=false;
        try {
            state.SetUnit(unit);
            state.Log(kind==UnitKind.Roll?"Рулон":"Поддон",number+" — запрос маркировки от ПЛК.","Принято");
            var tasks=new List<Task>();
            foreach(var marker in _markers) {
                if(marker.TryQueue(MarkerAction.PrintAndApply,key,unit,out var done))tasks.Add(done);
                else tasks.Add(Task.FromException(new InvalidOperationException($"Маркиратор {marker.Id} занят.")));
            }
            await Task.WhenAll(tasks);
            await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            completed=true;
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,frame.RequestSequence,frame.RequestSequence),ct,permit);
        } catch(Exception ex) {
            if(!completed) {
                using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try {await repository.SetRequestStageAsync(key,RequestStage.Uncertain,save.Token);}catch(Exception){state.SetDatabase(false);}
                try {await bus.WriteAsync(options.Id,new(PlcCommandCode.Reject,frame.RequestSequence,frame.RequestSequence),save.Token,permit);}catch(Exception){ }
            }
            if(_reported.Add(key))state.Log(options.Id,ex.Message,completed?"Ожидание подтверждения линии":"Проверить результат");
        }
    }
    private MarkerOptions settingsMarker(MarkerId id)=>settings.Markers.Single(m=>m.Id==id);
}

