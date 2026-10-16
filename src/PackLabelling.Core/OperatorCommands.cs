using System.Collections.Concurrent;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class OperatorCommands(RuntimeState state,IProductionRepository repository,IEnumerable<MarkerWorker> workers,ILabelPreviewRenderer? previews=null) {
    private readonly Dictionary<MarkerId,MarkerWorker> _markers=workers.ToDictionary(w=>w.Id);
    private readonly SemaphoreSlim _commands=new(1,1);
    public Task<UiReply> ExecuteAsync(UiRequest request,CancellationToken ct) {
        if(request.Kind==CommandKind.Snapshot)return Task.FromResult(new UiReply(request.Id,true,"",state.Snapshot()));
        if(request.Kind==CommandKind.Preview)return PreviewAsync(request,ct);
        // Lazy prevents concurrent GetOrAdd factories from executing the same command twice.
        return ExecuteCachedAsync(request,ct);
    }
    private async Task<UiReply> PreviewAsync(UiRequest request,CancellationToken ct) {
        try {
            var snapshot=state.Snapshot();
            var marker=request.Marker??throw new InvalidDataException("Не указан маркиратор.");
            if(!Enum.IsDefined(marker))throw new InvalidDataException("Неизвестный маркиратор.");
            var unit=marker==MarkerId.Roll?snapshot.Roll:snapshot.Pallet;
            if(unit is null)throw new InvalidDataException("Нет данных изделия для предпросмотра.");
            if(unit.Product.Code!=snapshot.Product.Code)throw new InvalidDataException("Данные изделия устарели.");
            if(previews is null)throw new InvalidDataException("Предпросмотр MXL недоступен в этом режиме.");
            var image=await previews.PreviewAsync(marker,unit,ct);
            return new(request.Id,true,"",state.Snapshot(),image);
        } catch(Exception ex) when(ex is not OperationCanceledException) {
            return new(request.Id,false,ex is InvalidDataException or IOException or ArgumentException?ex.Message:"Ошибка подготовки предпросмотра MXL.",state.Snapshot());
        }
    }
    private readonly ConcurrentDictionary<Guid,Lazy<Task<UiReply>>> _dedup=new();
    private Task<UiReply> ExecuteCachedAsync(UiRequest r,CancellationToken ct) {
        if(_dedup.Count>2000) {
            foreach(var key in _dedup.Where(x=>x.Value.IsValueCreated&&x.Value.Value.IsCompleted).Take(500).Select(x=>x.Key))
                _dedup.TryRemove(key,out _);
        }
        return _dedup.GetOrAdd(r.Id,_=>new Lazy<Task<UiReply>>(()=>HandleAsync(r,ct),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }
    private async Task<UiReply> HandleAsync(UiRequest r,CancellationToken ct) {
        await _commands.WaitAsync(ct);
        try {
            var snapshot=state.Snapshot();
            if(r.Kind==CommandKind.Pause) {
                state.SetRunning(false);state.Log("Система","Приём новых заданий приостановлен.","Пауза");
            } else if(r.Kind==CommandKind.Start) {
                if(!snapshot.DatabaseConnected || snapshot.Plcs.Any(p=>!p.CanCommand))throw new InvalidOperationException("Проверьте локальную PostgreSQL, данные продукта и подтверждение RUN/heartbeat всех ПЛК.");
                if(snapshot.Markers.Any(m=>m.Busy||m.CanApply||m.Error is not null))throw new InvalidOperationException("Завершите текущие задания и проверьте ошибки.");
                state.SetRunning(true);state.Log("Система","Приём заданий включён.","Пуск");
            } else if(r.Kind==CommandKind.SelectProduct) {
                if(snapshot.Running||state.AnyBusy||snapshot.Markers.Any(m=>m.CanApply))throw new InvalidOperationException("Смена продукта доступна после завершения заданий в паузе.");
                var product=await repository.GetProductAsync(r.ProductCode??"",ct);
                state.SetProduct(product);state.Log("Продукт","Выбран продукт "+product.Code+".","Готово");
            } else {
                if(snapshot.Running)throw new InvalidOperationException("Для ручных команд включите паузу.");
                if(!snapshot.DatabaseConnected)throw new InvalidOperationException("Локальная PostgreSQL или данные продукта не готовы.");
                var id=r.Marker??throw new ArgumentException("Маркиратор не указан.");
                var role=id==MarkerId.Roll?PlcRole.RollApplicator:id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator;
                state.RequirePlc(snapshot.Plcs.Single(p=>p.Role==role).Id);
                var unit=id==MarkerId.Roll?snapshot.Roll:snapshot.Pallet;
                if(unit is not null&&unit.Product.Code!=snapshot.Product.Code)throw new InvalidOperationException("Обновите данные текущего продукта.");
                var action=r.Kind switch {
                    CommandKind.Print=>MarkerAction.PrintOnly,CommandKind.Apply=>MarkerAction.ApplyLast,
                    CommandKind.Reset=>MarkerAction.Reset,_=>throw new ArgumentException("Неизвестная команда.")
                };
                if(!_markers[id].TryQueue(action,"manual/"+r.Id,unit,out var result))throw new InvalidOperationException("Маркиратор занят.");
                _=result.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                state.Log(id.ToString(),"Ручная команда принята: "+r.Kind,"Принято");
            }
            return new(r.Id,true,"Команда принята",state.Snapshot());
        } catch(Exception ex) when(ex is not OperationCanceledException) {return new(r.Id,false,ex.Message,state.Snapshot());}
        finally{_commands.Release();}
    }
}
