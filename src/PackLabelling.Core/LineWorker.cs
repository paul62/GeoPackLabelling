using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class LineWorker(PlcOptions options,EquipmentOptions settings,RuntimeState state,IProductionRepository repository,
    IEnumerable<MarkerWorker> allMarkers,PlcBus bus) : BackgroundService {
    private MarkerId Marker=>PlcAreas.Marker(options.Role);
    private readonly MarkerWorker? _marker=allMarkers.SingleOrDefault(m=>m.Id==PlcAreas.Marker(options.Role));
    private readonly HashSet<string> _reported=new();
    private (PlcFrame Request,long Since)? _applyPreparation;
    private (uint Sequence,uint Epoch,long Generation,long SentAt)? _rollCompletion;
    private (string OfferKey,string Unit,uint Sequence)? _verifiedWinderCycle;
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while(!ct.IsCancellationRequested) {
                var frame=state.Frame(options.Id);
                if(state.DatabaseAvailable&&Marker==MarkerId.Roll&&frame is {ContractVersion:5} numbered&&
                   (numbered.WinderSession==0||(numbered.WinderOfferActive&&numbered.RequestSequence==0))) {
                    try {await AssignWinderCycleAsync(numbered,ct);}
                    catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                    catch(Exception ex) {state.ReportLineFailure(options.Id,0,ex.Message);}
                    await Task.Delay(150,ct);
                    continue;
                }
                var resume=Marker==MarkerId.Roll?state.RollResume:null;
                if(resume is not null&&frame is not null&&!MatchesApply(resume,frame,resume.ApplyRequestSequence)){
                    state.ClearRollResume(resume);resume=null;
                }
                bool recovering=resume is not null&&frame is not null;
                if(recovering)frame=frame! with{Request=true,RequestSequence=resume!.ApplyRequestSequence};
                if(frame is not {Request:true,ApplyRequest:true,Fault:false}||_applyPreparation is {} waiting&&!SameRequest(waiting.Request,frame))
                    _applyPreparation=null;
                bool applyOnly=Marker==MarkerId.Roll&&frame is {Request:false,ApplyRequest:true,ApplyRequestSequence:>0,Fault:false};
                if(state.DatabaseAvailable&&frame is not null&&(applyOnly||frame is {Request:true,RequestSequence:>0})) {
                    uint sequence=applyOnly?frame.ApplyRequestSequence:frame.RequestSequence;
                    string key=PlcAreas.RequestKey(options,frame,sequence);
                    try {
                        if(Marker==MarkerId.Roll&&frame.ContractVersion==5)
                            await VerifyWinderCycleAsync(frame,sequence,ct);
                        if(applyOnly)await SendCompletedApplicationAsync(key,frame,ct);
                        else await HandleRequestAsync(key,frame,ct,recovering,resume);
                    }
                    catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                    catch(ReferenceDataUnavailableException ex) {
                        state.ReportLineFailure(options.Id,frame.RequestSequence,ex.Message);
                        if(_reported.Add(key))state.Log(options.Id,ex.Message,"Ожидание данных");
                        await Task.Delay(500,ct);
                    }
                    catch(Exception ex) {
                        if(_reported.Add(key))state.Log(options.Id,ex.Message,"Ошибка");
                        await Task.Delay(1000,ct);
                    }
                }
                await Task.Delay(100,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){ }
    }
    private async Task AssignWinderCycleAsync(PlcFrame offered,CancellationToken ct) {
        if(offered.Fault)return;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:offered.RunEpoch);
        bool bootstrap=offered.WinderSession==0;
        if(!bootstrap&&(!offered.WinderOfferActive||offered.WinderOffer==0||offered.UnitNumber==0))return;
        if(!bootstrap&&state.MarkingEnabled(Marker)&&!ArticleProductionRepository.ValidEkn(offered.ProductCode.Trim())) {
            state.ReportLineFailure(options.Id,0,"Неверный EKN намотчика.");
            return;
        }
        uint sequence=bootstrap?await repository.NextSequenceAsync(ct):
            await repository.AllocateWinderCycleAsync(
                WinderOfferKey(offered),WinderUnit(offered),ct);
        void Verify() {
            var current=state.RequirePlc(options.Id,permit.Generation,offered.RunEpoch).Frame;
            if(current.ContractVersion!=5||current.Fault||current.WinderSession!=offered.WinderSession||
               !bootstrap&&(current.RequestSequence!=0||!current.WinderOfferActive||
                   current.WinderOffer!=offered.WinderOffer||current.UnitNumber!=offered.UnitNumber||
                   current.ProductCode.Trim()!=offered.ProductCode.Trim()))
                throw new IOException("Запрос намотчика изменился до выдачи номера.");
        }
        await bus.WriteAsync(options.Id,new(PlcCommandCode.AssignWinderCycle,sequence,bootstrap?0:offered.WinderOffer),
            ct,permit,beforeCommit:Verify);
    }

    private string WinderOfferKey(PlcFrame frame)=>
        $"{options.Id}/{options.SequenceEpoch}/{frame.WinderSession}/{frame.WinderOffer}";
    private string WinderUnit(PlcFrame frame)=>RollIdentity(options,frame)+"/"+frame.ProductCode.Trim();

    private async Task VerifyWinderCycleAsync(PlcFrame frame,uint sequence,CancellationToken ct) {
        if(!frame.WinderOfferActive||frame.WinderOffer==0||frame.WinderSession==0)
            throw new InvalidDataException("Нет действующего запроса на номер цикла намотчика.");
        var identity=(WinderOfferKey(frame),WinderUnit(frame),sequence);
        if(_verifiedWinderCycle==identity)return;
        try {
            await repository.AllocateWinderCycleAsync(identity.Item1,identity.Item2,ct,expected:sequence);
            _verifiedWinderCycle=identity;
        } catch(InvalidOperationException ex) {
            throw new ReferenceDataUnavailableException(ex.Message);
        }
    }

    private async Task SendCompletedApplicationAsync(string key,PlcFrame frame,CancellationToken ct) {
        var request=await repository.ReadRequestAsync(key,ct);
        if(request is not {Stage:RequestStage.Completed}) {
            if(state.MarkingEnabled(Marker)&&request?.Stage is null or RequestStage.Queued)
                state.ReportLineFailure(options.Id,frame.ApplyRequestSequence,"Этикетка не подготовлена. Нажмите «Сброс».");
            return;
        }
        if(!CheckRollIdentity(request,frame,frame.ApplyRequestSequence))return;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        uint sequence=frame.ApplyRequestSequence;
        if(MatchesApply(frame,permit.Frame,sequence)) {
            await AcknowledgeCompletionAsync(frame,sequence,permit,ct);
            state.ClearLineFailure(options.Id);
        }
    }
    private async Task HandleRequestAsync(string key,PlcFrame frame,CancellationToken ct,bool recovering,PlcFrame? resume) {
        var kind=options.Role==PlcRole.RollLine?UnitKind.Roll:UnitKind.Pallet;
        var permit=state.RequirePlc(options.Id,expectedRunEpoch:frame.RunEpoch);
        if(!SameJob(frame,permit.Frame,recovering))return;
        if(Marker==MarkerId.Roll&&frame.UnitNumber==0) {
            state.ReportLineFailure(options.Id,frame.RequestSequence,"Нет номера рулона.");
            return;
        }
        if(Marker==MarkerId.Roll&&frame.ApplyRequest&&frame.ApplyRequestSequence!=frame.RequestSequence) {
            state.ReportLineFailure(options.Id,frame.RequestSequence,ApplyMismatch(frame,frame));
            return;
        }
        var request=await repository.AcceptRequestAsync(key,ct,Marker==MarkerId.Roll?RollIdentity(options,frame):null);
        if(Marker==MarkerId.Roll&&!CheckRollIdentity(request,frame,frame.RequestSequence))return;
        if(frame.Fault&&request.Stage!=RequestStage.Queued)return;
        if(request.Stage==RequestStage.Completed) {
            if(resume is not null)state.ClearRollResume(resume);
            await AcknowledgeCompletionAsync(frame,frame.RequestSequence,permit,ct);
            state.ClearLineFailure(options.Id);
            return;
        }
        if(!recovering&&request.Stage==RequestStage.Faulted) {
            await SendRejectAsync(frame,permit,ct);return;
        }
        if(!recovering&&request.Stage!=RequestStage.Queued) {
            if(_reported.Add(key))state.Log(options.Id,$"Проверьте запрос № {frame.RequestSequence}.","Проверить результат");return;
        }
        if(!state.MarkingEnabled(Marker)) {
            if(frame.Fault)return;
            _applyPreparation=null;
            using var bypass=state.TryBeginLine(kind,Marker,bypass:true);if(bypass is null)return;
            var bypassFrame=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
            if(!SameJob(frame,bypassFrame,recovering)||bypassFrame.Fault)return;
            await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            if(_reported.Add(key))state.Log(options.Id,"Пропущено: маркировка отключена. Запрос "+frame.RequestSequence+", изделие "+frame.UnitNumber+".","Без маркировки");
            await AcknowledgeCompletionAsync(frame,frame.RequestSequence,permit,ct);return;
        }
        if(repository is ArticleProductionRepository articles)await articles.TryRestoreConfirmedProductAsync(frame.ProductCode.Trim(),ct);
        var product=state.SelectedProduct;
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
        using var operation=state.TryBeginLine(kind,out var blocker,Marker,automatic:true,frozenContinuation:frozen is not null);
        if(operation is null) {
            if(blocker is not null)state.ReportLineFailure(options.Id,frame.RequestSequence,blocker);
            return;
        }
        var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
        if(!SameJob(frame,current,recovering)||current.Fault)return;
        var selected=state.SelectedProduct;
        if(!string.Equals(current.ProductCode.Trim(),selected.Code.Trim(),StringComparison.Ordinal)) {
            state.RequireBatchChange(options.Id,kind,frame.RequestSequence,current.ProductCode.Trim());return;
        }
        if(_marker is null) {
            await RejectQueuedAsync(key,frame,permit,"Маркиратор не настроен.",ct);
            return;
        }
        string number=frame.UnitNumber.ToString(options.NumberFormat,CultureInfo.InvariantCulture);
        if(frozen is null&&Marker==MarkerId.PalletSide2&&state.MarkingEnabled(MarkerId.PalletSide1)) {
            operation.Dispose();
            await Task.Delay(500,ct);
            return;
        }
        var unit=frozen??await repository.GetUnitAsync(kind,number,ct);
        if(unit.Product.Code!=selected.Code)throw new ReferenceDataUnavailableException("Код продукта изделия отличается от выбранного.");
        if(state.Batches is not null&&(unit.Product.Batch!=selected.Batch||unit.Product.BatchDate!=selected.BatchDate))throw new ReferenceDataUnavailableException("Первая сторона этого поддона относится к другой партии.");
        if(Marker==MarkerId.Roll)unit=unit with {LabelFields=(unit.LabelFields??ImmutableSortedDictionary<string,string>.Empty)
            .SetItem(ManualArticles.LineRequestKey,key)};
        try {
            _marker.ValidateTemplate(unit);
        } catch(Exception ex) when(ex is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException) {
            _applyPreparation=null;
            state.ReportLineFailure(options.Id,frame.RequestSequence,ex.Message);
            return;
        }
        current=state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch).Frame;
        if(!SameJob(frame,current,recovering)||current.Fault)return;
        if(!recovering&&ApplyPreparationExpired(current)) {
            await RejectUnpreparedAsync(key,frame,permit,ct);
            return;
        }
        string printKey=key;
        if(recovering&&request.Stage!=RequestStage.Queued){
            await repository.SetRequestStageAsync(key,RequestStage.Running,ct);
            printKey=key+"/reset/"+Guid.NewGuid().ToString("N");
        } else if(!await repository.TryStartRequestAsync(key,ct))return;
        if(resume is not null)state.ClearRollResume(resume);
        state.ClearLineFailure(options.Id);
        bool applied=false,completed=false;
        try {
            state.SetUnit(unit);
            using var preparationStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            if(!_marker.TryQueue(MarkerAction.PrintOnly,printKey,unit,out var preparation,lineOwned:true,preparationToken:preparationStop.Token))
                throw new InvalidOperationException("Маркиратор занят.");
            try {
                if(Marker==MarkerId.Roll)await WaitForPreparationAsync(preparation,frame,permit,ct,recovering);
                else await preparation;
            } catch {
                preparationStop.Cancel();
                try {await preparation;}catch(Exception) { /* The line retains the original failure. */ }
                throw;
            }
            _applyPreparation=null;
            _marker.RequireLineLabel(printKey);
            await bus.WriteAsync(options.Id,new(PlcCommandCode.Prepared,frame.RequestSequence,frame.RequestSequence),ct,permit);
            await WaitForApplyAsync(frame,permit,_marker,printKey,ct);
            void VerifyApply() {
                var actual=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
                if(!MatchesApply(frame,actual,frame.RequestSequence))throw new IOException(ApplyMismatch(frame,actual));
            }
            if(!_marker.TryQueue(MarkerAction.ApplyLast,printKey,unit,out var application,lineOwned:true,verifyApply:VerifyApply))
                throw new InvalidOperationException("Маркиратор занят перед нанесением.");
            await application;
            applied=true;
            if(Marker!=MarkerId.Roll)await repository.SetRequestStageAsync(key,RequestStage.Completed,ct);
            completed=true;
            // The roll is already committed in SQL. A lost line acknowledgement
            // may be retried, and must not interrupt a physical cycle that has ended.
            if(Marker==MarkerId.Roll)operation.Dispose();
            await AcknowledgeCompletionAsync(frame,frame.RequestSequence,permit,ct);
        } catch(Exception ex) {
            _applyPreparation=null;
            bool outcomeUnknown=applied||ex is ApplicationOutcomeUnknownException;
            if(!completed&&ex is not ApplicationOutcomeUnknownException)state.HoldAutomatic(Marker,ex.Message);
            if(ex is LabelPreparationTimeoutException)state.LogApplicatorWork(Marker,"Рулон",ex.Message,"Ошибка",showInMainJournal:false);
            if(!completed) {
                state.ReportLineFailure(options.Id,frame.RequestSequence,ex.Message);
                bool awaitingDecision=_marker.InvalidatePending("Цикл линии прерван: "+ex.Message)||state.ApplicationRecoveryPending(Marker);
                using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try {await repository.SetRequestStageAsync(key,outcomeUnknown||awaitingDecision?RequestStage.Uncertain:RequestStage.Faulted,save.Token);}catch(Exception){state.SetDatabase(false);}
                try {
                    if(!outcomeUnknown&&(!awaitingDecision||state.Frame(options.Id)?.ApplyRequest==true))
                        await SendRejectAsync(frame,permit,save.Token,recovering);
                }catch(Exception){ }
            }
            if(_reported.Add(key)||ex is LabelPreparationTimeoutException)
                state.Log(options.Id,ex.Message,completed?"Ожидание подтверждения линии":outcomeUnknown?"Проверить результат":"Ошибка");
        }
    }
    internal static string RollIdentity(PlcOptions line,PlcFrame frame)=>
        frame.UnitNumber.ToString(line.NumberFormat,CultureInfo.InvariantCulture);

    private bool CheckRollIdentity(RequestRecord request,PlcFrame frame,uint sequence) {
        if(request.UnitIdentity==RollIdentity(options,frame))return true;
        state.ReportLineFailure(options.Id,sequence,request.UnitIdentity is null
            ? $"Нужен новый номер запроса вместо {sequence}."
            : $"Номер запроса {sequence} уже использован для другого рулона.");
        return false;
    }

    private async Task AcknowledgeCompletionAsync(PlcFrame frame,uint sequence,PlcPermit permit,CancellationToken ct) {
        Action? verify=null;
        if(Marker==MarkerId.Roll) {
            if(_rollCompletion is {} sent&&sent.Sequence==sequence&&sent.Epoch==frame.RunEpoch&&
               sent.Generation==permit.Generation&&state.Clock.GetElapsedTime(sent.SentAt)<TimeSpan.FromSeconds(1))return;
            verify=()=>{
                var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
                if(current.Fault||!(current.ApplyRequest?MatchesApply(frame,current,sequence):SameRequest(frame,current)))
                    throw new IOException("Запрос намотчика изменился до подтверждения.");
            };
        }
        await bus.WriteAsync(options.Id,new(PlcCommandCode.Complete,sequence,sequence),ct,permit,beforeCommit:verify);
        if(Marker==MarkerId.Roll)_rollCompletion=(sequence,frame.RunEpoch,permit.Generation,state.Clock.GetTimestamp());
    }
    private static bool SameJob(PlcFrame expected,PlcFrame current,bool recovering)=>
        recovering?MatchesApply(expected,current,expected.RequestSequence):SameRequest(expected,current);
    private static bool MatchesApply(PlcFrame expected,PlcFrame current,uint sequence)=>
        current.ApplyRequest&&!current.Fault&&current.RunEpoch==expected.RunEpoch&&
        current.ApplyRequestSequence==sequence&&current.UnitNumber!=0&&current.UnitNumber==expected.UnitNumber&&
        string.Equals(current.ProductCode.Trim(),expected.ProductCode.Trim(),StringComparison.Ordinal);
    private string ApplyMismatch(PlcFrame expected,PlcFrame current) {
        if(current.UnitNumber!=expected.UnitNumber)
            return Marker==MarkerId.Roll?$"Ожидался рулон {expected.UnitNumber}, на позиции {current.UnitNumber}.":"Изменился номер поддона для наклеивания.";
        if(!current.ApplyRequest)return "Линия сняла запрос нанесения.";
        if(current.ApplyRequestSequence!=expected.RequestSequence)
            return $"Номер запроса нанесения {current.ApplyRequestSequence}, ожидался {expected.RequestSequence}.";
        if(!string.Equals(current.ProductCode.Trim(),expected.ProductCode.Trim(),StringComparison.Ordinal))
            return $"EKN линии изменился: {expected.ProductCode.Trim()} → {current.ProductCode.Trim()}.";
        return "Изменился запрос нанесения.";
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

    private async Task WaitForPreparationAsync(Task preparation,PlcFrame request,PlcPermit permit,CancellationToken ct,bool recovering) {
        while(!preparation.IsCompleted) {
            ct.ThrowIfCancellationRequested();
            var current=state.RequirePlc(options.Id,permit.Generation,request.RunEpoch).Frame;
            if(current.Fault)throw new PlcFaultException(options.Id,current.FaultCode);
            if(recovering&&!SameJob(request,current,true))
                throw new IOException(ApplyMismatch(request,current));
            if(!recovering&&current.Request&&!SameRequest(request,current))
                throw new IOException("Линия изменила изделие во время подготовки этикетки.");
            if(current.ApplyRequest&&!MatchesApply(request,current,request.RequestSequence))
                throw new IOException(ApplyMismatch(request,current));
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
        state.LogApplicatorWork(Marker,Marker==MarkerId.Roll?"Рулон":"Поддон",message,"Ошибка",showInMainJournal:false);
        _applyPreparation=null;
        await SendRejectAsync(frame,permit,ct);
    }

    private async Task SendRejectAsync(PlcFrame frame,PlcPermit permit,CancellationToken ct,bool recovering=false) {
        try {
            var current=state.RequirePlc(options.Id,permit.Generation,frame.RunEpoch).Frame;
            if(SameJob(frame,current,recovering))
                await bus.WriteAsync(options.Id,new(PlcCommandCode.Reject,frame.RequestSequence,frame.RequestSequence),ct,permit);
        } catch(Exception ex) when(ex is IOException or TimeoutException) {
            // The terminal request state is retained to deliver the rejection when the line reconnects.
        }
    }

    private sealed class LabelPreparationTimeoutException(string message):TimeoutException(message);

    private async Task WaitForApplyAsync(PlcFrame prepared,PlcPermit permit,MarkerWorker marker,string printKey,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(settings.ApplyRequestTimeoutMs);
        try {
            while(true) {
                var line=state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch).Frame;
                if(line.Fault)throw new PlcFaultException(options.Id,line.FaultCode);
                marker.RequireLineLabel(printKey);
                if(line.ApplyRequest) {
                    if(!MatchesApply(prepared,line,prepared.RequestSequence))throw new IOException(ApplyMismatch(prepared,line));
                    return;
                }
                if((Marker!=MarkerId.Roll||line.Request&&line.RequestSequence==prepared.RequestSequence)&&!SameRequest(prepared,line))
                    throw new IOException("Линия изменила изделие до окончания цикла маркировки.");
                await Task.Delay(50,timeout.Token);
            }
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException("Нет запроса наклеивания от линии.");}
    }
}


