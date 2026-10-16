using System.Collections.Concurrent;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class SimulationPlc(PlcOptions options) : IPlcTransport {
    private bool _closed;
    private uint _request=1,_unit=options.Role==PlcRole.RollLine?34827u:1284u,_print,_applied;
    private uint _printing,_applying;
    private DateTimeOffset _next=DateTimeOffset.UtcNow.AddSeconds(4),_printedAt,_appliedAt;
    private bool _offered,_label;
    private uint _heartbeat;
    private DateTimeOffset _heartbeatAt=DateTimeOffset.UtcNow;
    public Task ConnectAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();_closed=false;return Task.CompletedTask;}
    public Task<PlcFrame> ReadAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(_closed)throw new IOException("Simulated connection closed.");
        var now=DateTimeOffset.UtcNow;
        if((now-_heartbeatAt).TotalMilliseconds>=500){_heartbeat=unchecked(_heartbeat+1);_heartbeatAt=now;}
        bool line=options.Role is PlcRole.RollLine or PlcRole.PalletLine;
        if(line&&!_offered&&now>=_next)_offered=true;
        if(_printing!=0&&now>=_printedAt){_print=_printing;_printing=0;_label=true;}
        if(_applying!=0&&now>=_appliedAt){_applied=_applying;_applying=0;_label=false;}
        return Task.FromResult(new PlcFrame(line?_request:0,line&&_offered,_applying==0,_label,false,_unit,_print,_applied,true,_heartbeat,1));
    }
    public Task WriteAsync(PlcCommand command,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(_closed)throw new IOException("Simulated connection closed.");
        if(command.ExpectedRunEpoch!=1)throw new IOException("Simulated PLC rejected a stale RunEpoch.");
        switch(command.Code) {
            case PlcCommandCode.AnnouncePrint: _printing=command.JobSequence;_printedAt=DateTimeOffset.UtcNow.AddMilliseconds(550);break;
            case PlcCommandCode.Apply: _applying=command.JobSequence;_appliedAt=DateTimeOffset.UtcNow.AddMilliseconds(800);break;
            case PlcCommandCode.Complete:
            case PlcCommandCode.Reject:
                if(command.RequestSequence==_request){_offered=false;_request++;_unit++;_next=DateTimeOffset.UtcNow.AddSeconds(6);}break;
        }
        return Task.CompletedTask;
    }
    public void Abort()=>_closed=true;
    public ValueTask DisposeAsync(){Abort();return ValueTask.CompletedTask;}
}
public sealed class SimulationPrinter : IPrinterTransport {
    public Task SendAsync(byte[] bytes,Guid id,CancellationToken ct)=>Task.Delay(150,ct);
}
public sealed class SimulationRenderer : IPrintRenderer {
    public Task<byte[]> RenderAsync(PrintJob job,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(System.Text.Encoding.UTF8.GetBytes(job.Unit.Number));}
}
public sealed class SimulationRepository : IProductionRepository {
    private readonly object _gate=new();
    private uint _sequence;
    private readonly Dictionary<string,RequestRecord> _requests=[];
    private readonly Dictionary<(string,MarkerId),PrintJob> _jobs=[];
    public Task<ProductData> GetProductAsync(string code,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(code!="100241")throw new KeyNotFoundException("В имитации есть продукт 100241.");
        return Task.FromResult(new ProductData(code,"Упаковочный материал","261010-01",new DateOnly(2026,10,10)));
    }
    public async Task<UnitData> GetUnitAsync(UnitKind kind,string number,CancellationToken ct)=>new(kind,number,await GetProductAsync("100241",ct),kind==UnitKind.Roll?850:0,kind==UnitKind.Pallet?24:0);
    public Task<RequestRecord> AcceptRequestAsync(string key,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){if(!_requests.TryGetValue(key,out var r))_requests[key]=r=new(key,RequestStage.Queued);return Task.FromResult(r);}
    }
    public Task<bool> TryStartRequestAsync(string key,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){var r=_requests[key];if(r.Stage!=RequestStage.Queued)return Task.FromResult(false);_requests[key]=r with{Stage=RequestStage.Running};return Task.FromResult(true);}
    }
    public Task SetRequestStageAsync(string key,RequestStage stage,CancellationToken ct){ct.ThrowIfCancellationRequested();lock(_gate)_requests[key]=_requests[key] with{Stage=stage};return Task.CompletedTask;}
    public Task<PrintJob> GetOrCreateJobAsync(string key,MarkerId marker,UnitData unit,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){if(!_jobs.TryGetValue((key,marker),out var job))_jobs[(key,marker)]=job=new(Guid.NewGuid(),key,marker,unit,++_sequence,JobStage.Queued,DateTimeOffset.UtcNow);return Task.FromResult(job);}
    }
    public Task SetJobStageAsync(Guid id,JobStage stage,string? error,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){var key=_jobs.Single(p=>p.Value.Id==id).Key;_jobs[key]=_jobs[key] with{Stage=stage};}return Task.CompletedTask;
    }
    public Task<uint> NextSequenceAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(++_sequence);}
    public Task RecoverAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate){
            foreach(var k in _jobs.Where(p=>p.Value.Stage is JobStage.Sending or JobStage.Sent or JobStage.Printed).Select(p=>p.Key).ToArray())_jobs[k]=_jobs[k] with{Stage=JobStage.Uncertain};
            foreach(var k in _requests.Where(p=>p.Value.Stage==RequestStage.Running).Select(p=>p.Key).ToArray())_requests[k]=_requests[k] with{Stage=RequestStage.Uncertain};
        }return Task.CompletedTask;
    }
    public Task<bool> PingAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(true);}
    public PrintJob[] Jobs {get{lock(_gate)return _jobs.Values.ToArray();}}
    public Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();lock(_gate)return Task.FromResult(_jobs.Values.OrderByDescending(j=>j.CreatedUtc).Take(100).Select(j=>new PrintHistoryRow(j.Id,j.CreatedUtc,j.Marker,j.Unit.Number,j.Stage)).ToArray());
    }
}
