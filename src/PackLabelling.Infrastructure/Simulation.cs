using System.Collections.Concurrent;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class SimulationPlc(PlcOptions options,ApplicatorParameters? parameters=null,Func<bool>? labelsPrepared=null,Func<bool>? secondLabelsPrepared=null,bool automaticRequests=true) : IPlcTransport {
    public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct){
        if(status.Area==1&&_second is not null)return _second.PublishPcStatusAsync(status with{Area=0},ct);
        ct.ThrowIfCancellationRequested();lock(_gate){if(status.RunEpoch==1)_heartbeat=status.Heartbeat;}return Task.CompletedTask;
    }
    private readonly SimulationPlc? _second=PlcAreas.HasSecond(options)?new(PlcAreas.Expand([options]).Last(),parameters,secondLabelsPrepared,automaticRequests:automaticRequests):null;
    private readonly object _gate=new();
    private readonly ApplicatorCycle _cycle=new(parameters??new());
    private bool _closed,_offered,_applyRequested,_preparedNotice,_label;
    private uint _request=1,_unit=options.Role==PlcRole.RollLine?34827u:1284u,_heartbeat;
    private DateTimeOffset _next=DateTimeOffset.UtcNow.AddSeconds(4),_lastScan=DateTimeOffset.UtcNow,_stateAt=DateTimeOffset.UtcNow;
    private bool IsLine=>options.Role is PlcRole.RollLine or PlcRole.PalletLine or PlcRole.PalletSide2Line;
    public bool Prepared {get{lock(_gate)return _cycle.Step==ApplicatorStep.AwaitingApply;}}
    public Task ConnectAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();lock(_gate){_closed=false;_lastScan=DateTimeOffset.UtcNow;}return Task.CompletedTask;}
    private ApplicatorInputs Inputs(DateTimeOffset now) {
        int age=(int)(now-_stateAt).TotalMilliseconds;
        bool home=true,pad=false;
        if(_cycle.Step==ApplicatorStep.Forward){home=age<200;pad=age>=600;}
        if(_cycle.Step==ApplicatorStep.Returning){home=age>=600;_label=age<100;}
        return new(home,_label,pad);
    }
    public Task<PlcFrame> ReadAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate) {
            if(_closed)throw new IOException("Simulated connection closed.");
            var now=DateTimeOffset.UtcNow;
            if(IsLine) {
                if(automaticRequests&&!_offered&&now>=_next){_offered=true;_applyRequested=false;_preparedNotice=false;}
                if(_offered&&_preparedNotice&&labelsPrepared?.Invoke()==true)_applyRequested=true;
                return Task.FromResult(new PlcFrame(_request,_offered,true,false,false,_unit,0,0,true,_heartbeat,1,
                    ApplyRequest:_applyRequested,ApplyRequestSequence:_applyRequested?_request:0));
            }
            var inputs=Inputs(now);var old=_cycle.Step;
            _cycle.Scan(inputs,(int)Math.Clamp((now-_lastScan).TotalMilliseconds,0,60000));_lastScan=now;
            if(_cycle.Step!=old)_stateAt=now;
            return Task.FromResult(new PlcFrame(0,false,_cycle.Ready,_cycle.LabelReady,_cycle.Step==ApplicatorStep.Fault,_unit,
                _cycle.PrintedSequence,_cycle.AppliedSequence,true,_heartbeat,1,PrintPermitSequence:_cycle.PrintPermitSequence,
                Cycle:_cycle.Step,FaultCode:_cycle.Fault,HomePosition:inputs.Home,PadContact:inputs.PadContact,
                LowerPosition:inputs.LowerLimit,LabelPresent:inputs.Label));
        }
    }
    public void PrintCompleted() {lock(_gate){if(_cycle.Step==ApplicatorStep.Printing)_label=true;}}
    public Task<PlcFrame> ReadAreaAsync(byte area,CancellationToken ct)=>area==0?ReadAsync(ct):area==1&&_second is not null?_second.ReadAsync(ct):throw new ArgumentException("Unknown simulation area.");
    public Task WriteAsync(PlcCommand command,CancellationToken ct)=>WriteAsync(command,null,ct);
    public Task WriteAsync(PlcCommand command,Action? beforeCommit,CancellationToken ct) {
        if(command.Area==1&&_second is not null)return _second.WriteAsync(command with{Area=0},beforeCommit,ct);
        ct.ThrowIfCancellationRequested();lock(_gate) {
            if(_closed)throw new IOException("Simulated connection closed.");
            if(command.ExpectedRunEpoch!=1)throw new IOException("Simulated PLC rejected a stale RunEpoch.");
            beforeCommit?.Invoke();
            var now=DateTimeOffset.UtcNow;
            if(IsLine) {
                if(command.Code==PlcCommandCode.Prepared&&command.RequestSequence==_request&&_offered)_preparedNotice=true;
                if((command.Code is PlcCommandCode.Complete or PlcCommandCode.Reject)&&command.RequestSequence==_request) {
                    _offered=false;_applyRequested=false;_request++;_unit++;_next=now.AddSeconds(6);
                }
            } else {
                var before=_cycle.Step;_cycle.Scan(Inputs(now),0,command);
                if(before!=_cycle.Step)_stateAt=now;
            }
        }
        return Task.CompletedTask;
    }
    public void Abort(){lock(_gate)_closed=true;}
    public ValueTask DisposeAsync(){Abort();return ValueTask.CompletedTask;}
}
public sealed class SimulationPrinter(Action? completed=null) : IPrinterTransport {
    public async Task SendAsync(byte[] bytes,Guid id,CancellationToken ct){await Task.Delay(150,ct);completed?.Invoke();}
}
public sealed class SimulationRenderer : IPrintRenderer {
    public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(System.Text.Encoding.UTF8.GetBytes(job.Unit.Number));}
}
public sealed class SimulationRepository : IProductionRepository,IRollRecoveryStore {
    private readonly object _gate=new();
    private uint _sequence;
    private readonly Dictionary<string,RequestRecord> _requests=[];
    private readonly Dictionary<string,(uint Sequence,string UnitIdentity)> _winderOffers=[];
    private readonly Dictionary<(string,MarkerId),PrintJob> _jobs=[];
    private readonly HashSet<Guid> _printed=[];
    public Task<ProductData> GetProductAsync(string code,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(code!="100241")throw new KeyNotFoundException("В имитации есть продукт 100241.");
        return Task.FromResult(new ProductData(code,"Упаковочный материал","261010-01",new DateOnly(2026,10,10)));
    }
    public async Task<UnitData> GetUnitAsync(UnitKind kind,string number,CancellationToken ct)=>new(kind,number,await GetProductAsync("100241",ct),kind==UnitKind.Roll?850:0,kind==UnitKind.Pallet?24:0);
    public Task<UnitData?> ReadFrozenPalletAsync(string number,string productCode,CancellationToken ct) {
        lock(_gate)return Task.FromResult(_jobs.Values.Where(j=>j.Marker==MarkerId.PalletSide1&&j.Stage==JobStage.Applied&&j.Unit.Number==number&&j.Unit.Product.Code==productCode).OrderByDescending(j=>j.Sequence).FirstOrDefault()?.Unit);
    }
    public Task<RequestRecord?> ReadRequestAsync(string key,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(_requests.GetValueOrDefault(key));
    }
    public Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct,string? unitIdentity=null) {
        ct.ThrowIfCancellationRequested();
        lock(_gate) {
            if(!_requests.TryGetValue(key,out var request))_requests[key]=request=new(key,RequestStage.Queued,unitIdentity);
            if(unitIdentity is not null&&request is {Stage:RequestStage.Queued,UnitIdentity:null})
                _requests[key]=request=request with{UnitIdentity=unitIdentity};
            return Task.FromResult(request);
        }
    }
    public Task<bool> TryStartRequestAsync(string key,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){var r=_requests[key];if(r.Stage!=RequestStage.Queued)return Task.FromResult(false);_requests[key]=r with{Stage=RequestStage.Running};return Task.FromResult(true);}
    }
    public Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct){ct.ThrowIfCancellationRequested();lock(_gate)_requests[key]=_requests[key] with{Stage=stage};return Task.CompletedTask;}
    public Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){if(!_jobs.TryGetValue((key,marker),out var job))_jobs[(key,marker)]=job=new(Guid.NewGuid(),key,marker,unit,++_sequence,JobStage.Queued,DateTimeOffset.UtcNow);return Task.FromResult(job);}
    }
    public Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        lock(_gate) {
            var key=_jobs.Single(p=>p.Value.Id==id).Key;
            var job=_jobs[key];
            if(job.Stage==JobStage.Uncertain&&stage is JobStage.Sending or JobStage.Sent or JobStage.Failed)
                return Task.CompletedTask;
            if(stage==JobStage.Printed)_printed.Add(id);
            _jobs[key]=job with{Stage=stage};
            if(stage==JobStage.Applied)CompleteHeldRequest(job);
        }
        return Task.CompletedTask;
    }
    private void CompleteHeldRequest(PrintJob job) {
        if(job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey) is {} id&&_requests.TryGetValue(id,out var request))
            _requests[id]=request with{Stage=RequestStage.Completed};
    }
    public Task<uint> AllocateWinderCycleAsync(string offerKey,string unitIdentity,CancellationToken ct,uint expected=0) {
        ct.ThrowIfCancellationRequested();
        lock(_gate) {
            if(!_winderOffers.TryGetValue(offerKey,out var offer)&&expected==0)
                _winderOffers[offerKey]=offer=(++_sequence,unitIdentity);
            if(offer.UnitIdentity!=unitIdentity||expected!=0&&offer.Sequence!=expected)
                throw new InvalidOperationException("Номер цикла намотчика не подтверждён локальной базой.");
            return Task.FromResult(offer.Sequence);
        }
    }
    public Task<uint> NextSequenceAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(++_sequence);}
    public Task RecoverAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){
            foreach(var k in _jobs.Where(p=>p.Value.Stage is JobStage.Sending or JobStage.Sent or JobStage.Printed).Select(p=>p.Key).ToArray())_jobs[k]=_jobs[k] with{Stage=JobStage.Uncertain};
            foreach(var request in _requests.Values.Where(r=>r.Stage==RequestStage.Running).ToArray()) {
                bool couldHaveApplied=request.UnitIdentity is null||_jobs.Values.Any(job=>job.Marker==MarkerId.Roll&&job.Stage==JobStage.Uncertain&&HasRecoveryEvidence(job)&&
                    (job.RequestKey==request.Key||job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.LineRequestKey)==request.Key));
                _requests[request.Key]=request with{Stage=couldHaveApplied?RequestStage.Uncertain:RequestStage.Faulted};
            }
        }return Task.CompletedTask;
    }
    private bool HasRecoveryEvidence(PrintJob job)=>_printed.Contains(job.Id)||
        (job.RetryRoot is {} root&&_printed.Contains(root))||job.Unit.LabelFields?.GetValueOrDefault(ManualArticles.ApplicationCycleKey)=="1";

    public Task<RollRecoveryView[]> ReadRollRecoveriesAsync(CancellationToken ct) {
        lock(_gate)return Task.FromResult(_jobs.Values.GroupBy(j=>j.RetryRoot??j.Id).Where(g=>!g.Any(j=>j.Stage==JobStage.Applied)&&g.Any(HasRecoveryEvidence))
            .Select(g=>g.MaxBy(j=>j.Sequence)!).Where(j=>j.Stage==JobStage.Uncertain).Select(j=>new RollRecoveryView(j.Id,j.Unit.Number,j.Unit.Product.Code,j.Unit.LabelFields?.GetValueOrDefault("УникКод"),null,j.CreatedUtc,j.Marker,j.ApplicationAttempt,
                ManualArticles.RecoveryLineRequest(j.Unit,j.OriginalRequestKey??j.RequestKey))).ToArray());
    }
    public Task ConfirmManualRollAppliedAsync(Guid id,CancellationToken ct) {
        lock(_gate) {
            var key=_jobs.Single(p=>p.Value.Id==id).Key;
            var job=_jobs[key];
            if(job.Stage!=JobStage.Uncertain||!HasRecoveryEvidence(job)||
               _jobs.Values.Any(j=>(j.RetryRoot??j.Id)==(job.RetryRoot??job.Id)&&(j.Stage==JobStage.Applied||j.Sequence>job.Sequence)))
                throw new InvalidOperationException("Not pending.");
            _jobs[key]=job with{Stage=JobStage.Applied};CompleteHeldRequest(job);
        }return Task.CompletedTask;
    }
    public Task DiscardUnappliedRollAsync(Guid id,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        lock(_gate) {
            var key=_jobs.Single(p=>p.Value.Id==id).Key;
            var job=_jobs[key];
            if(job.Marker!=MarkerId.Roll||job.Stage!=JobStage.Uncertain||!HasRecoveryEvidence(job)||
               _jobs.Values.Any(j=>(j.RetryRoot??j.Id)==(job.RetryRoot??job.Id)&&(j.Stage==JobStage.Applied||j.Sequence>job.Sequence)))
                throw new InvalidOperationException("Not pending.");
            _jobs[key]=job with{Stage=JobStage.Failed};
            if(ManualArticles.RecoveryLineRequest(job.Unit,job.OriginalRequestKey??job.RequestKey) is {} lineKey&&
               _requests.TryGetValue(lineKey,out var request)&&request.Stage is RequestStage.Running or RequestStage.Uncertain)
                _requests[lineKey]=request with{Stage=RequestStage.Faulted};
        }
        return Task.CompletedTask;
    }
    public Task<PrintJob> CreateApplicationRetryAsync(Guid id,CancellationToken ct,string? lineRequestKey=null) {
        lock(_gate){var prior=_jobs.Values.Single(j=>j.Id==id);var root=prior.RetryRoot??prior.Id;
            if(prior.Stage!=JobStage.Uncertain||_jobs.Values.Any(j=>(j.RetryRoot??j.Id)==root&&(j.Stage==JobStage.Applied||j.ApplicationAttempt>prior.ApplicationAttempt)))throw new InvalidOperationException("Already retried or applied.");
            string key="retry/"+root.ToString("N")+"/"+(prior.ApplicationAttempt+1);
            var unit=prior.Unit;
            if(lineRequestKey is not null) {
                if(!_requests.TryGetValue(lineRequestKey,out var request)||request.Stage!=RequestStage.Queued||request.UnitIdentity!=unit.Number)
                    throw new InvalidOperationException("Новый запрос намотчика уже обработан или относится к другому рулону.");
                unit=ManualArticles.WithLineRequest(unit,lineRequestKey);
                _requests[lineRequestKey]=request with{Stage=RequestStage.Running};
            }
            var job=new PrintJob(Guid.NewGuid(),key,prior.Marker,unit,++_sequence,JobStage.Queued,
                DateTimeOffset.UtcNow,root,prior.ApplicationAttempt+1,prior.OriginalRequestKey??prior.RequestKey) {
                RetrySourceUnit=_jobs.Values.Single(j=>j.Id==root).Unit
            };
            _jobs[(key,job.Marker)]=job;
            return Task.FromResult(job);
        }
    }
    public Task<bool> PingAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(true);}
    public PrintJob[] Jobs {get{lock(_gate)return _jobs.Values.ToArray();}}
    public Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(_jobs.Values.Where(j=>j.Stage==JobStage.Applied).OrderByDescending(j=>j.CreatedUtc).Take(100).Select(j=>new PrintHistoryRow(j.Id,j.CreatedUtc,j.Marker,j.Unit.Number,j.Stage,Qr:j.Unit.LabelFields?.GetValueOrDefault("УникКод"))).ToArray());
    }
}


