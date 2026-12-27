using System.Collections.Concurrent;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class OperatorCommands(RuntimeState state,IProductionRepository repository,IEnumerable<MarkerWorker> workers,IPrintArtifactStore? artifacts=null,EquipmentOptions? options=null,EquipmentSettingsManager? settings=null,ILocalArticleCatalog? catalog=null,PlcBus? plcBus=null,IRollRecoveryStore? rollRecovery=null,IWindowsPrinterCatalog? windowsPrinters=null,IApplicationConfigurationStore? applicationConfiguration=null,IArticlePreviewSource? articlePreview=null,IArticleTemplateCatalog? articleTemplates=null) {
    private readonly Dictionary<MarkerId,MarkerWorker> _markers=workers.ToDictionary(w=>w.Id);
    private readonly SemaphoreSlim _commands=new(1,1);
    private readonly Dictionary<Guid,(BatchProductCandidate Candidate,ArticleRecord Article,PlcPermit Permit,long At,bool CurrentErpOnly)> _batchCandidates=[];
    public Task<UiReply> ExecuteAsync(UiRequest request,CancellationToken ct) {
        if(request.Kind==CommandKind.Snapshot)return Task.FromResult(new UiReply(request.Id,true,"",state.Snapshot()));
        if(request.Kind==CommandKind.Preview)return ReadPreviewAsync(request,ct);
        if(request.Kind==CommandKind.ListWindowsPrinters)return ReadWindowsPrintersAsync(request,ct);
        if(request.Kind==CommandKind.ReadPlcDb) {
            var data=state.ReadPlcDb(request.PlcId??"");
            return Task.FromResult(new UiReply(request.Id,data is not null,data is null?"Нет данных DB.":"",state.Snapshot(),PlcDb:data));
        }
        if(request.Kind==CommandKind.ReadSelectedTemplatePreview)return ReadSelectedTemplateAsync(request,ct);
        if(request.Kind==CommandKind.ReadArticlePreview)return ReadArticlePreviewAsync(request,ct);
        if(request.Kind==CommandKind.ListBatchProducts)return ListBatchProductsAsync(request,ct);
        if(request.Kind==CommandKind.ListLocalBatches)return ListBatchesAsync(request,ct);
        if(request.Kind==CommandKind.ReadCurrentErpBatch)return ReadCurrentErpBatchAsync(request,ct);
        if(request.Kind==CommandKind.AddLocalBatch)return Task.FromResult(new UiReply(request.Id,false,"Используйте «Выбрать из 1С».",state.Snapshot()));
        if(request.Kind==CommandKind.ReadPlcTrace)
            return Task.FromResult(new UiReply(request.Id,true,"",state.Snapshot(),
                PlcTrace:state.PlcTrace.Read(request.PlcId,request.TraceSession,request.TraceAfter)));
        if(request.Kind==CommandKind.ReadApplicatorJournal)
            return Task.FromResult(new UiReply(request.Id,true,"",state.Snapshot(),
                ApplicatorJournal:state.ReadApplicatorJournal()));
        // Lazy prevents concurrent GetOrAdd factories from executing the same command twice.
        return ExecuteCachedAsync(request,ct);
    }
    private async Task<UiReply> ReadSelectedTemplateAsync(UiRequest request,CancellationToken ct) {
        var snapshot=state.Snapshot();
        if(articlePreview is null||request.Marker is not {} marker||string.IsNullOrWhiteSpace(request.ProductCode)||snapshot.Product.Code!=request.ProductCode)
            return new(request.Id,false,"Макет недоступен.",snapshot);
        try {
            var preview=await articlePreview.ReadSelectedTemplateAsync(marker,snapshot.Product,ct);
            var current=state.Snapshot();
            return preview is null||current.Product!=snapshot.Product?new(request.Id,false,"Макет недоступен.",current):new(request.Id,true,"",current,preview);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ReadArticlePreviewAsync(UiRequest request,CancellationToken ct) {
        try {
            if(articlePreview is null)throw new InvalidOperationException("Служба не поддерживает подстановку артикула в просмотре. Обновите службу и интерфейс.");
            var data=await articlePreview.ReadAsync(request.Marker??MarkerId.Roll,request.ProductCode,request.PreviewSource??PreviewArticleSource.Local,ct,request.PreviewTemplate,request.ProductEkn);
            return new(request.Id,true,"",state.Snapshot(),ArticlePreview:data);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ListBatchProductsAsync(UiRequest request,CancellationToken ct) {
        try {
            if(catalog is not ILocalBatchCatalog batches||request.BatchId is not >0)
                throw new InvalidOperationException("Выберите партию.");
            var (rows,rollCount)=await batches.ListBatchProductsAsync(request.BatchId.Value,request.Offset,request.PageSize,ct);
            return new(request.Id,true,"",state.Snapshot(),BatchProducts:rows,BatchRollCount:rollCount);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ListBatchesAsync(UiRequest request,CancellationToken ct) {
        try {
            if(catalog is not ILocalBatchCatalog batches)throw new InvalidOperationException("Таблица партий недоступна.");
            var page=await batches.ListBatchesAsync(request.Offset,request.PageSize,ct,request.BatchId);
            return new(request.Id,true,"",state.Snapshot(),Batches:page);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ReadCurrentErpBatchAsync(UiRequest request,CancellationToken ct) {
        try {
            if(repository is not ArticleProductionRepository articles)throw new InvalidOperationException("Удалённая БД не настроена.");
            var product=await articles.ReadCurrentErpBatchAsync(ct);
            return new(request.Id,true,"",state.Snapshot(),CurrentErpBatch:product);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ReadWindowsPrintersAsync(UiRequest request,CancellationToken ct) {
        try {
            if(windowsPrinters is null)throw new InvalidOperationException("Служба не предоставляет список принтеров Windows.");
            var list=await windowsPrinters.ReadAsync(ct);
            return new(request.Id,true,"",state.Snapshot(),WindowsPrinters:list);
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
    }
    private async Task<UiReply> ReadPreviewAsync(UiRequest request,CancellationToken ct) {
        try {
            if(artifacts is null || request.JobId is null)throw new InvalidOperationException("Архив отпечатков недоступен.");
            var artifact=await artifacts.ReadArtifactAsync(request.JobId.Value,ct)??throw new InvalidOperationException("Для задания нет сохранённого изображения.");
            artifact.Validate();
            return new(request.Id,true,"",state.Snapshot(),new(artifact.Info,artifact.Png));
        } catch(Exception ex) when(ex is not OperationCanceledException){return new(request.Id,false,ex.Message,state.Snapshot());}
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
            if(r.Kind==CommandKind.RestartEquipmentService&&r.DeferRestart) {
                if(!state.TryStopForSavedSettings())return new(r.Id,false,"",state.Snapshot());
            } else if(r.Kind is CommandKind.StopForSettings or CommandKind.RestartEquipmentService) {
                bool settingsStop=r.Kind==CommandKind.StopForSettings;
                using var change=state.BeginConfigurationChange(requireMarkingStopped:settingsStop);
                state.ConfigurationSaved();
                state.Log("Настройки",settingsStop?"Служба останавливается для сохранения параметров администратором.":
                    "Служба останавливается для перезапуска.","Останов");
            } else if(r.Kind==CommandKind.SaveApplicationSettings) {
                if(applicationConfiguration is null)throw new InvalidOperationException("Полные настройки не поддерживаются этой службой.");
                using var change=state.BeginConfigurationChange();
                try {
                    await applicationConfiguration.SaveAsync(r.ApplicationSettingsJson??throw new ArgumentException("Настройки не переданы."),
                        r.ExpectedConfigurationRevision??throw new ArgumentException("Версия настроек не передана."),ct);
                    state.ConfigurationSaved();
                } catch(Exception ex) when(ex is IOException or OperationCanceledException) {state.ConfigurationSaved(uncertain:true);throw;}
                state.Log("Настройки","Настройки приложения сохранены в реестре. Перезапустите службу.","Перезапуск");
            } else if(r.Kind is CommandKind.ConfirmManualRollApplied or CommandKind.RetryApplication) {
                if(rollRecovery is null)throw new InvalidOperationException("Локальная база восстановления не настроена.");
                var id=r.JobId??throw new ArgumentException("Не указано задание.");
                if(state.AnyBusy||snapshot.Configuration?.Blocked==true||snapshot.Markers.Any(m=>m.Busy||m.CanApply)||!snapshot.DatabaseConnected)
                    throw new InvalidOperationException("Для восстановления завершите движения и проверьте аппликатор.");
                var pending=(await rollRecovery.ReadRollRecoveriesAsync(ct)).SingleOrDefault(x=>x.JobId==id)??throw new InvalidOperationException("Запрос восстановления устарел.");
                if(state.AutomaticEnabled(pending.Marker))throw new InvalidOperationException("Автоматический приём этого узла должен быть заблокирован до восстановления.");
                var applicator=options?.Markers.Single(m=>m.Id==pending.Marker)??throw new InvalidOperationException("Аппликатор не настроен.");
                var frame=state.RequirePlc(applicator.ApplicatorPlcId).Frame;
                if(!frame.HomePosition||frame.PadContact||frame.LowerPosition||frame.LabelPresent)throw new InvalidOperationException("Аппликатор должен быть дома, подушка свободна.");
                if(r.Kind==CommandKind.RetryApplication) {
                    var role=pending.Marker==MarkerId.Roll?PlcRole.RollLine:pending.Marker==MarkerId.PalletSide1?PlcRole.PalletLine:PlcRole.PalletSide2Line;
                    var line=options is null?null:PlcAreas.Expand(options.Plcs).SingleOrDefault(p=>p.Role==role);
                    PlcPermit? winderRetry=null;
                    if(line is not null&&pending.Marker==MarkerId.Roll&&
                       state.Frame(line.Id) is {ContractVersion:6,Request:true,ApplyRequest:true} roll&&
                       LineWorker.RollIdentity(line,roll)==pending.UnitNumber&&roll.ProductCode.Trim()==pending.ProductCode.Trim()) {
                        var active=state.RequirePlc(line.Id,expectedRunEpoch:roll.RunEpoch);
                        if(active.Frame is not {ContractVersion:6,Request:true,ApplyRequest:true,Fault:false,
                           WinderOfferActive:true,WinderSession:>0,WinderOffer:>0 and <uint.MaxValue,RequestSequence:>0}||
                           !SameApplicationRequest(roll,active.Frame)||active.Frame.ProductCode.Trim()!=pending.ProductCode.Trim()||
                           active.Frame.RequestSequence!=active.Frame.ApplyRequestSequence)
                            throw new InvalidOperationException("Намотчик не подтвердил текущий запрос этого рулона.");
                        winderRetry=active;
                    } else if(pending.LineRequestKey is {} key) {
                        if(line is null)throw new InvalidOperationException("Нет канала линии.");
                        var current=state.RequirePlc(line.Id).Frame;
                        uint sequence=current.ApplyRequest?current.ApplyRequestSequence:current.RequestSequence;
                        string currentKey=PlcAreas.RequestKey(line,current,sequence);
                        string number=LineWorker.RollIdentity(line,current);
                        if(pending.Marker==MarkerId.Roll&&current is {ApplyRequest:true,Fault:false,ApplyRequestSequence:>0,UnitNumber:>0}&&
                           currentKey!=key&&number!=pending.UnitNumber) {
                            var currentRequest=await repository.ReadRequestAsync(currentKey,ct);
                            if(currentRequest is {Stage:RequestStage.Completed or RequestStage.Running or RequestStage.Uncertain}||
                               (currentRequest?.UnitIdentity is {} unit&&unit!=number))
                                throw new InvalidOperationException("Нужен новый запрос на текущий рулон.");
                            if(!_markers[pending.Marker].TryQueue(MarkerAction.Reset,"operator-repeat/"+r.Id,null,out var clear))
                                throw new InvalidOperationException("Маркиратор занят.");
                            await clear.WaitAsync(ct);
                            if(state.Frame(line.Id) is not {} actual||!SameApplicationRequest(current,actual))
                                throw new InvalidOperationException("Рулон на позиции нанесения изменился.");
                            await rollRecovery.DiscardUnappliedRollAsync(id,ct);
                            state.RollRecoveries(await rollRecovery.ReadRollRecoveriesAsync(ct));
                            state.FinishApplicationRecovery(pending.Marker);
                            state.ClearLineFailure(line.Id);
                            state.ResumeRollAtApply(actual);
                            return new(r.Id,true,"Начат цикл для текущего рулона.",state.Snapshot());
                        }
                        if(!(current.ApplyRequest||current.Request)||current.Fault||sequence==0||currentKey!=key||
                            (current.Request&&current.ApplyRequest&&current.RequestSequence!=sequence)||
                            current.ProductCode.Trim()!=pending.ProductCode.Trim()||number!=pending.UnitNumber)
                            throw new InvalidOperationException("Линия больше не подтверждает это изделие.");
                    } else if(line is not null&&state.Frame(line.Id) is ({Request:true} or {ApplyRequest:true}))
                        throw new InvalidOperationException("Линия уже запрашивает маркировку.");
                    if(!_markers[pending.Marker].TryQueue(MarkerAction.RetryApplication,"retry/"+r.Id,null,out var task,failedJob:id,winderRetry:winderRetry))throw new InvalidOperationException("Маркиратор занят.");
                    _=task.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                } else {
                    if(!_markers[pending.Marker].TryQueue(MarkerAction.Reset,"manual-confirm/"+r.Id,null,out var reset))
                        throw new InvalidOperationException("Маркиратор занят.");
                    await reset.WaitAsync(ct);
                    await rollRecovery.ConfirmManualRollAppliedAsync(id,ct);
                    state.Marker(pending.Marker,m=>m with{Error=null,CanApply=false,ManualLabelReady=false,Phase="Ожидание",Printer="Готов"});
                    state.FinishApplicationRecovery(pending.Marker);
                }
                state.RollRecoveries(await rollRecovery.ReadRollRecoveriesAsync(ct));
                return new(r.Id,true,"Решение оператора принято.",state.Snapshot());
            } else if(r.Kind==CommandKind.SetServiceOutput) {
                if(plcBus is null)throw new InvalidOperationException("Диспетчер ПЛК недоступен.");
                string plc=r.PlcId??throw new ArgumentException("Не указан ПЛК.");
                string output=r.OutputName??throw new ArgumentException("Не указан выход.");
                bool active=r.OutputState??throw new ArgumentException("Не указано состояние.");
                using(state.BeginServiceWrite(plc,output)) {
                    await plcBus.SetServiceOutputAsync(plc,output,active,ct);
                }
                state.ServiceOutputSent(plc,output,active);
                return new(r.Id,true,"Команда отправлена; состояние будет считано с ПЛК.",state.Snapshot());
            } else if(r.Kind==CommandKind.ListArticleTemplates) {
                var choices=articleTemplates?.List(ct)??new([],[]);
                return new(r.Id,true,"",state.Snapshot(),ArticleTemplates:choices);
            } else if(r.Kind==CommandKind.SetManualTemplateMode) {
                var marker=r.Marker??throw new ArgumentException("Выберите маркиратор.");
                bool enabled=r.Enabled??throw new ArgumentException("Укажите режим макета.");
                if(enabled&&r.PreviewTemplate is {} file) {
                    var catalogued=articleTemplates?.List(ct);
                    var choices=marker==MarkerId.Roll?catalogued?.Roll:catalogued?.Pallet;
                    if(choices?.Contains(file,StringComparer.OrdinalIgnoreCase)!=true)
                        throw new InvalidDataException("Выберите макет из каталога.");
                }
                state.SetManualTemplateMode(marker,enabled,enabled?r.PreviewTemplate:null);
            } else if(r.Kind==CommandKind.ReadArticleForEdit) {
                if(catalog is not IEditableArticleCatalog editable)throw new InvalidOperationException("Редактирование артикулов не поддерживается службой. Обновите службу и интерфейс.");
                var article=await editable.ReadArticleForEditAsync(r.ProductCode??throw new ArgumentException("Выберите артикул."),ct);
                if(articleTemplates is not null)article=article with{Templates=articleTemplates.ForEditor(article)};
                return new(r.Id,true,"",state.Snapshot(),ArticleEdit:article,ArticleTemplates:articleTemplates?.List(ct));
            } else if(r.Kind is CommandKind.UpdateLocalArticle or CommandKind.DeleteLocalArticle) {
                if(catalog is not IEditableArticleCatalog editable)throw new InvalidOperationException("Редактирование артикулов не поддерживается службой.");
                if(!snapshot.DatabaseConnected)throw new InvalidOperationException("Нет связи с локальной SQL-базой.");
                string key=r.ProductCode??throw new ArgumentException("Выберите артикул.");
                string version=r.ExpectedArticleVersion??throw new ArgumentException("Повторно откройте артикул.");
                bool delete=r.Kind==CommandKind.DeleteLocalArticle;
                var draft=delete?null:r.ManualArticle??throw new ArgumentException("Данные артикула не переданы.");
                bool changesKey=delete||ManualArticles.Validate(draft!).Ekn!=key;
                if(draft?.Templates is {} requested)articleTemplates?.Validate(requested,ct);
                using var identityChange=changesKey||draft?.Templates is not null?state.BeginArticleIdentityChange(key):null;
                if(delete)await editable.DeleteLocalArticleAsync(key,version,ct);
                else await editable.UpdateLocalArticleAsync(key,version,draft!,ct);
                foreach(var token in _batchCandidates.Where(x=>x.Value.Article.Code==key).Select(x=>x.Key).ToArray())_batchCandidates.Remove(token);
                if(repository is ArticleProductionRepository articles) {
                    if(changesKey)state.ClearChangedArticle(key,articles.ClearSelectedArticle);
                    else if(draft?.Templates is not null)await articles.RefreshSelectedTemplatesAsync(key,ct);
                }
                string message=delete?"Артикул удалён из локального каталога.":"Изменения сохранены локально.";
                state.Log("Артикул",key+" · "+message,"Сохранено");
                return new(r.Id,true,message,state.Snapshot());
            } else if(r.Kind==CommandKind.CreateManualArticle) {
                if(catalog is not IManualArticleCatalog manual)throw new InvalidOperationException("Ручное добавление артикулов недоступно.");
                if(!snapshot.DatabaseConnected)throw new InvalidOperationException("Нет связи с локальной SQL-базой.");
                var draft=r.ManualArticle??throw new ArgumentException("Данные нового артикула не переданы.");
                var article=ManualArticles.Validate(draft);
                if(draft.Templates is {} requested)articleTemplates?.Validate(requested,ct);
                await manual.CreateManualArticleAsync(draft,ct);
                state.Log("Артикул","Добавлен вручную: "+article.Code+".","Сохранено");
                return new(r.Id,true,"Артикул сохранён в локальной базе. Текущий продукт не изменён.",state.Snapshot());
            } else if(r.Kind==CommandKind.ListLocalArticles) {
                if(catalog is null)throw new InvalidOperationException("Локальная база артикулов недоступна.");
                var page=await catalog.ListArticlesAsync(r.Offset,r.PageSize,ct);
                return new(r.Id,true,"",state.Snapshot(),Articles:page);
            } else if(r.Kind==CommandKind.GetEquipmentSettings || r.Kind==CommandKind.SaveEquipmentSettings) {
                if(settings is null)throw new InvalidOperationException("Менеджер настроек оборудования недоступен.");
                var view=r.Kind==CommandKind.GetEquipmentSettings?await settings.ReadAsync(ct):
                    await settings.SaveAsync(r.EquipmentSettings??throw new ArgumentException("Настройки не переданы."),
                        r.ExpectedSettingsRevision??throw new ArgumentException("Версия настроек не передана."),ct);
                return new(r.Id,true,"",state.Snapshot(),EquipmentSettings:view);
            } else if(r.Kind==CommandKind.SetMarking) {
                state.SetMarking(r.UnitKind??throw new ArgumentException("Тип изделия не указан."),r.Enabled??throw new ArgumentException("Состояние маркировки не указано."),r.Marker);
            } else if(r.Kind is CommandKind.Pause or CommandKind.Start) {
                throw new InvalidOperationException("Общие ПУСК и ПАУЗА не используются. Управляйте маркировкой рулона и поддона чекбоксами.");
            } else if(r.Kind==CommandKind.LookupBatchProduct) {
                var articles=repository as ArticleProductionRepository??throw new InvalidOperationException("Настройте подключение к 1С и ErpArticles.Enabled для поиска партии.");
                var change=r.BatchChange??throw new ArgumentException("Запрос смены партии не указан.");
                var permit=state.RequireBatchProduct(change);
                var found=r.CurrentErpBatchOnly
                    ?await articles.ReadBatchCandidateAsync(change.LineProductCode,ct,currentRequest:change)
                    :await articles.ReadBatchCandidateAsync(change.LineProductCode,ct);
                var article=found.Article;
                state.RequireBatchProduct(change,permit.Generation,permit.Frame.RunEpoch);
                var displayed=found.Offline&&state.Batches is {} batches?batches.ApplyStoredManualBatch(article):article;
                var product=displayed.Product();
                var candidate=new BatchProductCandidate(Guid.NewGuid(),change,product,found.Offline,product.BatchDate==DateOnly.MinValue||state.Batches?.RequiresNewBatch(article)==true,false);
                foreach(var key in _batchCandidates.Where(x=>x.Value.Candidate.Request.LineId==change.LineId || state.Clock.GetElapsedTime(x.Value.At)>TimeSpan.FromMinutes(2)).Select(x=>x.Key).ToArray())_batchCandidates.Remove(key);
                if(_batchCandidates.Count>=8)_batchCandidates.Clear();
                _batchCandidates[candidate.Token]=(candidate,article,permit,state.Clock.GetTimestamp(),r.CurrentErpBatchOnly&&!found.Offline);
                return new(r.Id,true,found.Offline?"1С недоступна. Локальный артикул.":"Найдена одна строка 1С.",state.Snapshot(),BatchProduct:candidate);
            } else if(r.Kind==CommandKind.ConfirmBatchProduct) {
                var articles=repository as ArticleProductionRepository??throw new InvalidOperationException("Источник 1С не настроен.");
                if(r.SelectionToken is not {} token || !_batchCandidates.TryGetValue(token,out var selected) ||
                    r.BatchChange!=selected.Candidate.Request || state.Clock.GetElapsedTime(selected.At)>TimeSpan.FromMinutes(2))
                    throw new InvalidOperationException("Результат поиска устарел. Повторите поиск партии.");
                state.RequireBatchProduct(selected.Candidate.Request,selected.Permit.Generation,selected.Permit.Frame.RunEpoch);
                if(selected.CurrentErpOnly) {
                    var current=await articles.ReadCurrentBatchCandidateAsync(selected.Candidate.Request,ct);
                    if(current.BatchTimeLocal!=selected.Article.BatchTimeLocal||BatchCoordinator.Fingerprint(current)!=BatchCoordinator.Fingerprint(selected.Article))
                        throw new InvalidOperationException("Партия в 1С изменилась. Проверьте её повторно.");
                    state.RequireBatchProduct(selected.Candidate.Request,selected.Permit.Generation,selected.Permit.Frame.RunEpoch);
                }
                if(state.AnyBusy||snapshot.Markers.Any(m=>m.CanApply))throw new InvalidOperationException("Для смены партии завершите задания и нанесение всех подготовленных этикеток.");
                await RequirePalletFinishedAsync(ct);
                var cached=state.Batches is null?await articles.CacheRemoteArticleAsync(selected.Article,ct):await articles.ConfirmBatchAsync(selected.Candidate,selected.Article,r.BatchNumber,r.BatchDate,ct);
                ct.ThrowIfCancellationRequested();
                state.ConfirmBatchProduct(selected.Candidate.Request,selected.Permit,cached.Product(),()=>articles.SelectArticle(cached,selected.Candidate.Offline));
                _batchCandidates.Remove(token);
                await RefreshUnitsAsync(ct);
                state.Log("Партия",$"{cached.Product().Batch} · EKN {selected.Candidate.Product.Code}","Подтверждена");
            } else if(r.Kind==CommandKind.DeleteLocalBatch) {
                if(catalog is not ILocalBatchCatalog batches||repository is not ArticleProductionRepository articles)
                    throw new InvalidOperationException("Таблица партий недоступна.");
                if(r.BatchId is not >0)throw new ArgumentException("Выберите партию.");
                using var deletion=state.BeginManualBatchSelection();
                if(await batches.DeleteEmptyBatchAsync(r.BatchId.Value,ct))
                    state.ClearChangedArticle(snapshot.Product.Code,articles.ClearSelectedArticle);
                return new(r.Id,true,"Партия удалена.",state.Snapshot());
            } else if(r.Kind==CommandKind.SelectManualBatch) {
                var articles=repository as ArticleProductionRepository??throw new InvalidOperationException("Таблица партий недоступна.");
                if(r.ProductEkn?.Trim() is not {Length:>0} ekn||r.BatchDate is not {} date||!int.TryParse(r.BatchNumber,out int number))
                    throw new ArgumentException("Выберите артикул и партию.");
                using var selection=state.BeginManualBatchSelection();
                await RequirePalletFinishedAsync(ct);
                var cached=await articles.SelectManualBatchAsync(ekn,number,date,r.CurrentErpBatchOnly,ct);
                var product=cached.Product();
                state.ConfirmManualBatchProduct(product,()=>articles.SelectArticle(cached,offline:!r.CurrentErpBatchOnly));
                _batchCandidates.Clear();
                await RefreshUnitsAsync(ct);
                state.Log("Партия",$"{product.Batch} · EKN {product.Code}","Подтверждена");
            } else if(r.Kind==CommandKind.SelectProduct) {
                if(!state.MarkingStopped||state.AnyBusy||snapshot.Markers.Any(m=>m.CanApply))throw new InvalidOperationException("Для смены продукта отключите маркировку рулона и поддона и завершите задания.");
                var product=await repository.GetProductAsync(r.ProductCode??"",ct);
                state.SetProduct(product);
                await RefreshUnitsAsync(ct);
                state.Log("Продукт","Выбран продукт "+product.Code+".","Готово");
            } else {
                if(state.ConfigurationBlocked)throw new InvalidOperationException("Перезапустите службу.");
                if(r.Kind!=CommandKind.Reset&&!snapshot.DatabaseConnected)throw new InvalidOperationException("Нет связи с локальной SQL-базой.");
                var id=r.Marker??throw new ArgumentException("Маркиратор не указан.");
                bool standalonePrint=r.Kind==CommandKind.Print;
                if(r.Kind!=CommandKind.Reset&&!standalonePrint&&!state.MarkingEnabled(id))throw new InvalidOperationException("Маркировка этого типа изделия отключена.");
                if(state.LineBusy(id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet))throw new InvalidOperationException("Линия уже выполняет цикл этого маркиратора. Ручные команды заблокированы до завершения цикла.");
                if(r.Kind is CommandKind.PrintAndApply or CommandKind.Apply)state.RequirePrinter(id);
                if(standalonePrint&&state.Batches?.AdmissionReason(snapshot.Product) is {} batchReason)
                    throw new InvalidOperationException(batchReason);
                if(r.Kind==CommandKind.Reset&&options is not null){
                    var marker=options.Markers.Single(m=>m.Id==id);
                    var before=state.RequirePlc(marker.ApplicatorPlcId).Frame;
                    if(!before.Fault&&before.Cycle is not (ApplicatorStep.Idle or ApplicatorStep.AwaitingApply))
                        throw new InvalidOperationException("Аппликатор завершает движение.");
                    if(!_markers[id].TryQueue(MarkerAction.Reset,"reset/"+r.Id,null,out var reset))throw new InvalidOperationException("Маркиратор занят.");
                    await reset.WaitAsync(ct);
                    if(id==MarkerId.Roll&&state.MarkingEnabled(id)&&!state.ApplicationRecoveryPending(id)){
                        var line=options.Plcs.SingleOrDefault(p=>p.Role==PlcRole.RollLine);
                        if(snapshot.DatabaseConnected&&line is not null&&
                            state.Frame(line.Id) is {ApplyRequest:true,ApplyRequestSequence:>0,UnitNumber:>0,Fault:false} apply) {
                            var request=await repository.ReadRequestAsync(ApplicationRequestKey(line,apply),ct);
                            if(request is null||request.Stage==RequestStage.Queued||
                                (request.Stage==RequestStage.Faulted&&request.UnitIdentity==LineWorker.RollIdentity(line,apply))) {
                                state.ClearLineFailure(line.Id);
                                state.ResumeRollAtApply(apply);
                            }
                        }
                    }
                    return new(r.Id,true,"Сброс выполнен.",state.Snapshot());
                }
                if(r.Kind==CommandKind.Apply&&!snapshot.Markers.Single(m=>m.Id==id).ManualLabelReady)
                    throw new InvalidOperationException("На подушке нет этикетки ручной печати.");
                var unit=id==MarkerId.Roll?snapshot.Roll:snapshot.Pallet;
                string? manualLineRequest=null;
                Action? verifyManualApply=null;
                if(r.Kind==CommandKind.PrintAndApply){
                    if(!uint.TryParse(r.ManualUnitNumber,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out uint number)||number==0)
                        throw new InvalidOperationException(id==MarkerId.Roll?"Введите номер рулона.":"Введите номер поддона.");
                    var kind=id==MarkerId.Roll?UnitKind.Roll:UnitKind.Pallet;
                    var role=id==MarkerId.Roll?PlcRole.RollLine:id==MarkerId.PalletSide1?PlcRole.PalletLine:PlcRole.PalletSide2Line;
                    var line=options is null?null:PlcAreas.Expand(options.Plcs).FirstOrDefault(p=>p.Role==role);
                    if(state.ApplicationRecoveryPending(id))
                        throw new InvalidOperationException("Подтвердите результат нанесения.");
                    if(line is not null&&state.Frame(line.Id) is {ApplyRequest:true} apply) {
                        bool rejected=await IsRejectedApplicationRequestAsync(line,apply,ct);
                        if(state.Frame(line.Id) is {ApplyRequest:true} current) {
                            if(!rejected||!SameApplicationRequest(apply,current))
                                throw new InvalidOperationException("Дождитесь завершения запроса нанесения линии.");
                            if(id==MarkerId.Roll) {
                                if(current.UnitNumber!=number)throw new InvalidOperationException("Номер рулона отличается от запроса намотчика.");
                                manualLineRequest=ApplicationRequestKey(line,current);
                                verifyManualApply=()=>{
                                    if(state.Frame(line.Id) is not {} actual||!SameApplicationRequest(current,actual))
                                        throw new IOException("Рулон на позиции нанесения изменился.");
                                };
                            }
                        }
                    }
                    unit=await repository.GetUnitAsync(kind,number.ToString(line?.NumberFormat??"D6",System.Globalization.CultureInfo.InvariantCulture),ct);
                }
                if(r.Kind==CommandKind.Print&&unit is null)throw new InvalidOperationException(string.IsNullOrWhiteSpace(snapshot.Product.Code)?
                    "Нет данных для печати: артикул EKN и партия.":id==MarkerId.Roll?"Нет данных для печати: номер рулона.":"Нет данных для печати: номер поддона.");
                if(unit is not null&&r.Kind==CommandKind.Apply) {
                    var line=snapshot.Plcs.SingleOrDefault(p=>p.Role==(unit.Kind==UnitKind.Roll?PlcRole.RollLine:PlcRole.PalletLine));
                    if(line is not null&&state.Frame(line.Id) is {Request:true} offered) {
                        string format=options?.Plcs.SingleOrDefault(p=>p.Id==line.Id)?.NumberFormat??"D6";
                        if(unit.Number!=offered.UnitNumber.ToString(format,System.Globalization.CultureInfo.InvariantCulture))
                            throw new InvalidOperationException("Номер изделия линии отличается от данных маркировки. Обновите данные перед ручной командой.");
                    }
                }
                if(r.Kind!=CommandKind.Reset&&unit is not null&&unit.Product.Code!=snapshot.Product.Code)throw new InvalidOperationException("Обновите данные текущего продукта.");
                if(r.Kind is (CommandKind.Print or CommandKind.PrintAndApply)&&unit is not null) {
                    var fields=unit.LabelFields?.ToBuilder()??System.Collections.Immutable.ImmutableSortedDictionary.CreateBuilder<string,string>(StringComparer.Ordinal);
                    string? qrEnabled=fields.GetValueOrDefault("QREnabled");
                    if(qrEnabled=="1"||string.Equals(qrEnabled,"true",StringComparison.OrdinalIgnoreCase)) {
                        fields["УникКод"]=OfflineQrCode.Generate(fields.GetValueOrDefault("QRSiteAddress"),fields.GetValueOrDefault("QRManufacturer"),
                            state.Clock.GetUtcNow(),options?.ErpArticles.OfflineQr??new());
                        QrRules.BindVariablePart(fields);
                    }
                    fields.Remove(ManualArticles.LineRequestKey);
                    if(manualLineRequest is not null)fields[ManualArticles.LineRequestKey]=manualLineRequest;
                    unit=unit with{LabelFields=state.FreezeArticleLayout(id,unit.Product.Code,
                        fields.ToImmutable())};
                    _markers[id].ValidateTemplate(unit);
                }
                if(standalonePrint&&unit is not null) {
                    await _markers[id].PrintWithoutApplicatorAsync("manual/"+r.Id,unit,ct);
                    return new(r.Id,true,"Этикетка отправлена.",state.Snapshot());
                }
                var action=r.Kind switch {
                    CommandKind.Apply=>MarkerAction.ApplyLast,CommandKind.PrintAndApply=>MarkerAction.PrintAndApply,
                    CommandKind.Reset=>MarkerAction.Reset,_=>throw new ArgumentException("Неизвестная команда.")
                };
                if(!_markers[id].TryQueue(action,"manual/"+r.Id,unit,out var result,verifyApply:verifyManualApply))throw new InvalidOperationException("Маркиратор занят.");
                _=result.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            }
            return new(r.Id,true,"Команда принята",state.Snapshot());
        } catch(Exception ex) when(ex is not OperationCanceledException) {return new(r.Id,false,ex.Message,state.Snapshot());}
        finally{_commands.Release();}
    }
    private async Task<bool> IsRejectedApplicationRequestAsync(PlcOptions line,PlcFrame frame,CancellationToken ct) {
        if(frame.ApplyRequestSequence==0)return false;
        return await repository.ReadRequestAsync(ApplicationRequestKey(line,frame),ct) is {Stage:RequestStage.Faulted} request&&
            (line.Role!=PlcRole.RollLine||request.UnitIdentity==LineWorker.RollIdentity(line,frame));
    }
    private static string ApplicationRequestKey(PlcOptions line,PlcFrame frame)=>
        PlcAreas.RequestKey(line,frame,frame.ApplyRequestSequence);
    private static bool SameApplicationRequest(PlcFrame expected,PlcFrame current)=>
        current.ApplyRequest&&current.RunEpoch==expected.RunEpoch&&current.ApplyRequestSequence==expected.ApplyRequestSequence&&
        current.UnitNumber==expected.UnitNumber;
    private async Task RequirePalletFinishedAsync(CancellationToken ct) {
        if(state.Batches is null||options is null)return;
        var snapshot=state.Snapshot();
        foreach(var line in PlcAreas.Expand(options.Plcs).Where(p=>p.Role==PlcRole.PalletSide2Line)) {
            if(state.Frame(line.Id) is not {Request:true,RequestSequence:>0} frame||frame.ProductCode.Trim()!=snapshot.Product.Code.Trim())continue;
            var frozen=await repository.ReadFrozenPalletAsync(frame.UnitNumber.ToString(line.NumberFormat,System.Globalization.CultureInfo.InvariantCulture),snapshot.Product.Code,ct);
            if(frozen is null||frozen.Product.Batch!=snapshot.Product.Batch||frozen.Product.BatchDate!=snapshot.Product.BatchDate)continue;
            var request=await repository.AcceptRequestAsync($"{line.Id}/{line.SequenceEpoch}/{frame.RequestSequence}",ct);
            if(request.Stage!=RequestStage.Completed)throw new InvalidOperationException("Завершите вторую сторону начатого поддона перед сменой партии.");
        }
    }
    private async Task RefreshUnitsAsync(CancellationToken ct) {
        if(repository is not ArticleProductionRepository || options is null)return;
        foreach(var line in options.Plcs.Where(p=>p.Role is PlcRole.RollLine or PlcRole.PalletLine)) {
            if(state.Frame(line.Id) is {UnitNumber:>0} frame) {
                try {state.SetUnit(await repository.GetUnitAsync(line.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet,
                    frame.UnitNumber.ToString(line.NumberFormat,System.Globalization.CultureInfo.InvariantCulture),ct));}
                catch(Exception ex) when(ex is InvalidDataException or ReferenceDataUnavailableException){state.Log("Артикул",ex.Message,"Проверьте параметры");}
            }
        }
    }
}

