using System.Buffers.Binary;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

var cases=new (string,Func<Task>)[] {
    ("IPC framing and size limits",Framing),
    ("Atomic request and job deduplication",Deduplication),
    ("Interrupted jobs require reconciliation",Recovery),
    ("One PLC failure does not block another",PlcIsolation),
    ("A single PLC serializes reads and writes",PlcSerialization),
    ("Transport success is not print confirmation",NoFalsePrintConfirmation),
    ("Uncertain print is not retried",NoDuplicatePrint),
    ("Both pallet sides run independently",PalletIndependence),
    ("Namespace URI survives index changes",OpcUaChecks.NamespaceRemapping),
    ("Insecure endpoints are rejected",OpcUaChecks.EndpointSecurity),
    ("Bad and uncertain OPC UA values are rejected",OpcUaChecks.QualityAndTypes),
    ("Mixed OPC UA snapshots are retried",OpcUaChecks.ConsistentSnapshot),
    ("An odd status revision is never published",OpcUaChecks.IncompleteSnapshot),
    ("Partial writes never commit a command",OpcUaChecks.PartialWrite),
    ("Asynchronous write acceptance never commits",OpcUaChecks.AsynchronousWrite),
    ("Command revisions recover and wrap",OpcUaChecks.RevisionRecovery),
    ("RUN requires two heartbeat changes",HeartbeatChecks.Startup),
    ("Good stale values cannot keep RUN alive",HeartbeatChecks.StaleGoodValues),
    ("Heartbeat rollover and wall-clock changes are safe",HeartbeatChecks.RolloverAndClock),
    ("Late responses require a new qualification",HeartbeatChecks.LateResponse),
    ("A restart invalidates old permits and pauses reception",HeartbeatChecks.Restart),
    ("Blocked I/O cannot keep cached PLC state usable",HeartbeatChecks.IndependentExpiry),
    ("A suspended virtual clock revokes cached permissions",HeartbeatChecks.SuspendedGuestClock),
    ("PLC health fields require exact UA types and quality",OpcUaChecks.HealthQualityAndTypes),
    ("A command without a RUN epoch is never written",OpcUaChecks.MissingEpoch),
    ("Queued commands are discarded on PLC restart",HeartbeatChecks.QueuedCommand),
    ("Stopped and frozen PLC programs block writes",HeartbeatChecks.WorkerStopAndFreeze),
    ("An idle printed job becomes uncertain on restart",IdlePrintRestart),
    ("The anonymized MXL retains cells, merges and anchors",LabelChecks.SourceLayout),
    ("Malformed and oversized MXL inputs are rejected",LabelChecks.InvalidInput),
    ("Printer language, dpi and required data are explicit",LabelChecks.RequiredData),
    ("QR and EAN decode from the final print raster",LabelChecks.BarcodeRoundTrip),
    ("Fingerprint RLL and ZSim recover the same raster",LabelChecks.PrinterRoundTrip),
    ("A rotated pallet layout fits the PM43 printhead",LabelChecks.Rotation),
    ("Missing data and invalid EAN stop before printing",LabelChecks.InvalidFields),
    ("Label fields remain canonical and old jobs stay compatible",LabelChecks.FieldSerialization),
    ("The service renders frozen fields and confines paths",LabelChecks.ServiceRenderer),
    ("Frozen PNG and PRN survive source changes and IPC",PreviewChecks.FreezeAndIpc),
    ("An archive failure stops before the printer",PreviewChecks.ArchiveFailureBlocksPrint),
    ("ERP selections refresh local articles and work offline",ArticleChecks.RefreshAndOffline)
};
int failed=0;
foreach(var(name,run)in cases) {
    try{await run();Console.WriteLine("PASS "+name);}
    catch(Exception ex){failed++;Console.WriteLine("FAIL "+name+": "+ex.Message);}
}
if(args.Contains("--database-integration"))failed+=await DatabaseIntegrationChecks.RunAsync(Directory.GetCurrentDirectory());
return failed==0?0:1;

static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
static async Task Eventually(Func<bool> test,int ms=2500) {
    using var c=new CancellationTokenSource(ms);
    while(!test())await Task.Delay(20,c.Token);
}
static async Task ExpectFailure(Task t){try{await t;throw new Exception("Expected failure.");}catch(Exception ex)when(ex.Message!="Expected failure."){}}
static async Task Framing() {
    using var data=new MemoryStream();
    var r=new UiRequest(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll);
    await PipeWire.WriteAsync(data,r,default);data.Position=0;
    Check(await PipeWire.ReadAsync<UiRequest>(data,default)==r,"Round trip mismatch.");
    using var invalid=new MemoryStream();byte[] prefix=new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(prefix,PipeWire.MaximumFrame+1);invalid.Write(prefix);invalid.Position=0;
    await ExpectFailure(PipeWire.ReadAsync<UiRequest>(invalid,default));
}
static async Task Deduplication() {
    var repo=new SimulationRepository();
    var accept=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.AcceptRequestAsync("same",default)));
    Check(accept.All(r=>r.Stage==RequestStage.Queued),"Unexpected request state.");
    var starts=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.TryStartRequestAsync("same",default)));
    Check(starts.Count(x=>x)==1,"Request was started twice.");
    var unit=await repo.GetUnitAsync(UnitKind.Roll,"034827",default);
    var jobs=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>repo.GetOrCreateJobAsync("same",MarkerId.Roll,unit,default)));
    Check(jobs.Select(j=>j.Id).Distinct().Count()==1,"Duplicate print job.");
    var changed=unit with{LengthMetres=100};
    Check((await repo.GetOrCreateJobAsync("same",MarkerId.Roll,changed,default)).Unit.LengthMetres==850,"Frozen job data changed.");
}
static async Task Recovery() {
    var repo=new SimulationRepository();var u=await repo.GetUnitAsync(UnitKind.Roll,"034827",default);
    foreach(var stage in new[]{JobStage.Sending,JobStage.Sent,JobStage.Printed,JobStage.Applied}) {
        var job=await repo.GetOrCreateJobAsync(stage.ToString(),MarkerId.Roll,u,default);
        await repo.SetJobStageAsync(job.Id,stage,null,default);
    }
    await repo.AcceptRequestAsync("active",default);await repo.TryStartRequestAsync("active",default);
    await repo.RecoverAsync(default);
    Check(repo.Jobs.Count(j=>j.Stage==JobStage.Uncertain)==3,"Interrupted jobs were not blocked.");
    Check(repo.Jobs.Count(j=>j.Stage==JobStage.Applied)==1,"Confirmed applied job was changed.");
    Check((await repo.AcceptRequestAsync("active",default)).Stage==RequestStage.Uncertain,"Request restarted automatically.");
}
static async Task PlcIsolation() {
    var a=new PlcOptions{Id="bad",Role=PlcRole.RollLine,PollMs=50,IoTimeoutMs=200};
    var b=new PlcOptions{Id="good",Role=PlcRole.PalletLine,PollMs=50,IoTimeoutMs=200};
    var settings=new EquipmentOptions{Plcs=[a,b]};var state=new RuntimeState(settings);
    var bad=new FakePlc{FailReads=true};var good=new FakePlc();
    using var wa=new PlcWorker(a,()=>bad,state);using var wb=new PlcWorker(b,()=>good,state);
    await wa.StartAsync(default);await wb.StartAsync(default);
    try{await Eventually(()=>good.Reads>=6);Check(state.Frame("good") is not null,"Healthy PLC blocked.");Check(state.Frame("bad") is null,"Failed PLC marked connected.");}
    finally{await wa.StopAsync(default);await wb.StopAsync(default);}
}
static async Task PlcSerialization() {
    var p=new PlcOptions{Id="one",Role=PlcRole.RollLine,PollMs=50,IoTimeoutMs=500};
    var state=new RuntimeState(new(){Plcs=[p]});var fake=new FakePlc();
    using var worker=new PlcWorker(p,()=>fake,state);await worker.StartAsync(default);
    try {
        await Eventually(()=>state.Frame("one") is not null);
        await Task.WhenAll(Enumerable.Range(1,15).Select(i=>worker.WriteAsync(new(PlcCommandCode.Reset,(uint)i),default)));
        Check(fake.MaximumConcurrent==1,"Concurrent operations used the same PLC connection.");
    } finally{await worker.StopAsync(default);}
}
static async Task NoFalsePrintConfirmation() {
    await using var f=new Fixture();f.Plcs[MarkerId.Roll].ConfirmPrint=false;
    await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"no-ack",f.Roll,out var done),"Queue rejected.");
    await ExpectFailure(done.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"Network send counted as printed.");
    Check(f.Plcs[MarkerId.Roll].Applications==0,"Application was triggered without print confirmation.");
}
static async Task NoDuplicatePrint() {
    await using var f=new Fixture();f.Printers[MarkerId.Roll].Fail=true;await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"ambiguous",f.Roll,out var first),"Queue rejected.");
    await ExpectFailure(first.WaitAsync(TimeSpan.FromSeconds(3)));
    await Eventually(()=>!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Busy);
    f.Plcs[MarkerId.Roll].ClearLabel();await Task.Delay(80);
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintAndApply,"ambiguous",f.Roll,out var second),"Queue rejected.");
    await ExpectFailure(second.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Printers[MarkerId.Roll].Calls==1,"Ambiguous print retransmitted.");
    Check(f.Repository.Jobs.Single().Stage==JobStage.Uncertain,"Ambiguous job was not retained.");
}
static async Task PalletIndependence() {
    await using var f=new Fixture();f.Printers[MarkerId.PalletSide2].Fail=true;await f.Start();
    Check(f.Markers[MarkerId.PalletSide1].TryQueue(MarkerAction.PrintAndApply,"pallet",f.Pallet,out var first),"Side 1 rejected.");
    Check(f.Markers[MarkerId.PalletSide2].TryQueue(MarkerAction.PrintAndApply,"pallet",f.Pallet,out var second),"Side 2 rejected.");
    await first.WaitAsync(TimeSpan.FromSeconds(3));await ExpectFailure(second.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Repository.Jobs.Single(j=>j.Marker==MarkerId.PalletSide1).Stage==JobStage.Applied,"Healthy pallet side blocked.");
    Check(f.Repository.Jobs.Single(j=>j.Marker==MarkerId.PalletSide2).Stage==JobStage.Uncertain,"Side 2 failure lost.");
}
static async Task IdlePrintRestart() {
    await using var f=new Fixture();await f.Start();
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.PrintOnly,"idle-print",f.Roll,out var done),"Print was rejected.");
    await done.WaitAsync(TimeSpan.FromSeconds(3));
    Check(f.Repository.Jobs.Single().Stage==JobStage.Printed,"Print was not confirmed.");
    f.Plcs[MarkerId.Roll].Epoch=2;
    await Eventually(()=>f.Repository.Jobs.Single().Stage==JobStage.Uncertain);
    await Eventually(()=>f.State.Snapshot().Plcs.Single(p=>p.Id==MarkerId.Roll.ToString()).CanCommand);
    Check(!f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).CanApply,"A stale printed job was offered for application.");
    Check(f.Markers[MarkerId.Roll].TryQueue(MarkerAction.ApplyLast,"old-apply",null,out var apply),"Apply request was not queued for validation.");
    await ExpectFailure(apply.WaitAsync(TimeSpan.FromSeconds(3)));
    Check(f.Plcs[MarkerId.Roll].Applications==0&&f.Printers[MarkerId.Roll].Calls==1,"Restart caused application or reprinting.");
}

sealed class CountingPrinter : IPrinterTransport {
    public int Calls;public bool Fail;
    public Task SendAsync(byte[] b,Guid id,CancellationToken ct){ct.ThrowIfCancellationRequested();Interlocked.Increment(ref Calls);if(Fail)throw new IOException("Injected lost acknowledgement.");return Task.CompletedTask;}
}
sealed class FakePlc : IPlcTransport {
    private int _active;
    public int MaximumConcurrent,Reads,Applications;
    public bool FailReads,ConfirmPrint=true;
    private uint _printed,_applied,_heartbeat;private bool _label;
    public uint Epoch=1;
    public Task ConnectAsync(CancellationToken ct)=>Task.CompletedTask;
    private async Task Operation(CancellationToken ct) {
        int active=Interlocked.Increment(ref _active);MaximumConcurrent=Math.Max(MaximumConcurrent,active);
        try{await Task.Delay(5,ct);}finally{Interlocked.Decrement(ref _active);}
    }
    public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
        await Operation(ct);Interlocked.Increment(ref Reads);if(FailReads)throw new IOException("Injected disconnect.");
        return new(0,false,true,_label,false,0,_printed,_applied,true,++_heartbeat,Epoch);
    }
    public async Task WriteAsync(PlcCommand c,CancellationToken ct) {
        await Operation(ct);
        if(c.ExpectedRunEpoch!=Epoch)throw new IOException("Injected epoch mismatch.");
        if(c.Code==PlcCommandCode.AnnouncePrint&&ConfirmPrint){_printed=c.JobSequence;_label=true;}
        if(c.Code==PlcCommandCode.Apply){Interlocked.Increment(ref Applications);_applied=c.JobSequence;_label=false;}
        if(c.Code==PlcCommandCode.Reset)_label=false;
    }
    public void ClearLabel()=>_label=false;
    public void Abort(){}
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}
sealed class Fixture : IAsyncDisposable {
    public readonly SimulationRepository Repository=new();
    public readonly Dictionary<MarkerId,FakePlc> Plcs=[];
    public readonly Dictionary<MarkerId,CountingPrinter> Printers=[];
    public readonly Dictionary<MarkerId,MarkerWorker> Markers=[];
    public readonly RuntimeState State;
    public readonly UnitData Roll=new(UnitKind.Roll,"034827",new("100241","Материал","261010-01",new(2026,10,10)),850,0);
    public readonly UnitData Pallet=new(UnitKind.Pallet,"001284",new("100241","Материал","261010-01",new(2026,10,10)),0,24);
    private readonly List<Microsoft.Extensions.Hosting.BackgroundService> _workers=[];
    public Fixture(Func<RuntimeState,IPrintRenderer>? renderFactory=null) {
        var o=new EquipmentOptions{PrintedTimeoutMs=250,ApplyTimeoutMs=500};
        foreach(var id in Enum.GetValues<MarkerId>()) {
            o.Plcs.Add(new(){Id=id.ToString(),Role=id==MarkerId.Roll?PlcRole.RollApplicator:id==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator,PollMs=50,IoTimeoutMs=500});
            o.Markers.Add(new(){Id=id,ApplicatorPlcId=id.ToString()});Plcs[id]=new();Printers[id]=new();
        }
        State=new(o);var connections=o.Plcs.Select(p=>new PlcWorker(p,()=>Plcs[Enum.Parse<MarkerId>(p.Id)],State)).ToArray();
        _workers.AddRange(connections);var bus=new PlcBus(connections,State);
        foreach(var m in o.Markers) {
            var print=new PrintWorker(m,Printers[m.Id],Repository);_workers.Add(print);
            var marker=new MarkerWorker(m,o,State,Repository,renderFactory?.Invoke(State)??new SimulationRenderer(),print,bus);_workers.Add(marker);Markers[m.Id]=marker;
        }
    }
    public async Task Start(){foreach(var w in _workers)await w.StartAsync(default);await WaitReady();}
    private async Task WaitReady(){using var ct=new CancellationTokenSource(2500);while(State.Snapshot().Plcs.Any(p=>!p.CanCommand))await Task.Delay(20,ct.Token);}
    public async ValueTask DisposeAsync(){foreach(var w in _workers.AsEnumerable().Reverse()){await w.StopAsync(default);w.Dispose();}}
}
