using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class EquipmentSettingsChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static async Task Fails<T>(Func<Task> run) where T:Exception {
        try{await run();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);
    }
    public static EquipmentOptions Options(bool simulation=true) {
        var options=new EquipmentOptions{Simulation=simulation,StationId="settings-check",LineNumber=3,ConnectionString="private-remote-credentials"};
        foreach(var role in Enum.GetValues<PlcRole>().Where(r=>r!=PlcRole.PalletSide2Line))options.Plcs.Add(new(){Id=role.ToString(),Role=role,EndpointUrl=$"s7://192.168.1.{10+(int)role}:102",S7=new(){DbNumber=100+(int)role}});
        foreach(var marker in Enum.GetValues<MarkerId>())options.Markers.Add(new(){Id=marker,Transport="Tcp",Host=$"192.168.2.{10+(int)marker}",Port=9100,ApplicatorPlcId=(marker==MarkerId.Roll?PlcRole.RollApplicator:marker==MarkerId.PalletSide1?PlcRole.PalletSide1Applicator:PlcRole.PalletSide2Applicator).ToString()});
        return options;
    }
    public static EquipmentConnectionSettings Values(EquipmentOptions options,int line=17)=>EquipmentConnections.Normalize(options,
        EquipmentConnections.Current(options) with{LineNumber=line,Devices=EquipmentConnections.Current(options).Devices.Select((d,i)=>d with{IpAddress=$"192.168.{line}.{i+1}"}).ToArray()});
    public static Task WindowsPrinterQueue() {
        var options=Options();
        var legacy=EquipmentConnections.Current(options) with{LineNumber=21};
        var marker=options.Markers.Single(m=>m.Id==MarkerId.Roll);
        marker.Transport="WindowsDriver";marker.WindowsPrinterName="PM43 - Roll";marker.WindowsDpi=300;
        var current=EquipmentConnections.Current(options);
        var queue=current.Devices.Single(x=>x.Kind==NetworkDeviceKind.WindowsPrinter);
        Check(queue.Id=="Roll"&&queue.IpAddress=="PM43 - Roll"&&queue.Port==0,
            "The settings view treated a Windows printer queue as an IP endpoint.");
        var changed=current with{Devices=current.Devices.Select(d=>d.Kind==NetworkDeviceKind.WindowsPrinter?
            d with{IpAddress="PM43 - Packing Line"}:d).ToArray()};
        EquipmentConnections.Apply(options,changed);
        Check(marker.WindowsPrinterName=="PM43 - Packing Line"&&marker.Host=="192.168.2.10",
            "Windows print queue changes incorrectly rewrote network addresses.");
        var normalized=EquipmentConnections.Normalize(options,changed with{Devices=changed.Devices.Select(d=>
            d.Kind==NetworkDeviceKind.WindowsPrinter?d with{IpAddress="PM43 - Roll",Port=9100}:d).ToArray()});
        Check(normalized.Devices.Single(d=>d.Kind==NetworkDeviceKind.WindowsPrinter).Port==0,
            "The Windows queue retained an irrelevant TCP port.");
        // An existing local DB may still contain a legacy TCP/FTP printer address.
        // When the operator changes transport, preserve the queue declared in config.
        var restart=Options();restart.Markers[0].Transport="WindowsDriver";
        restart.Markers[0].WindowsPrinterName="PM43 - Roll";
        EquipmentConnections.Apply(restart,legacy);
        Check(restart.Markers[0].WindowsPrinterName=="PM43 - Roll"&&restart.LineNumber==21,
            "Migrating legacy printer settings overrode the configured Windows queue.");
        return Task.CompletedTask;
    }
    public static Task Validation() {
        var options=Options();var values=Values(options);
        void Reject(EquipmentConnectionSettings invalid){bool failed=false;try{EquipmentConnections.Normalize(options,invalid);}catch(ArgumentException){failed=true;}Check(failed,"Invalid settings were accepted.");}
        foreach(int line in new[]{0,-1,1000000})Reject(values with{LineNumber=line});
        foreach(string ip in new[]{"","plc.local","opc.tcp://192.168.1.2:4840","0.0.0.0","255.255.255.255","224.1.2.3","192.168.1.999","127.1","01.2.3.4","::","ff02::1"})
            Reject(values with{Devices=values.Devices.Select((d,i)=>i==0?d with{IpAddress=ip}:d).ToArray()});
        foreach(int port in new[]{0,65536})Reject(values with{Devices=values.Devices.Select((d,i)=>i==0?d with{Port=port}:d).ToArray()});
        Reject(values with{Devices=values.Devices.Skip(1).ToArray()});
        Reject(values with{Devices=values.Devices.Select((d,i)=>i==0?d with{Id="unknown"}:d).ToArray()});
        Reject(values with{Devices=values.Devices.Select((d,i)=>i==0?values.Devices[1]:d).ToArray()});
        options.Simulation=false;
        Reject(values with{Devices=values.Devices.Select(d=>d.Kind==NetworkDeviceKind.Plc?d with{IpAddress="192.168.99.1"}:d).ToArray()});
        Reject(values with{Devices=values.Devices.Select(d=>d.Kind==NetworkDeviceKind.Printer?d with{IpAddress="192.168.99.2"}:d).ToArray()});
        var ipv6=values with{Devices=values.Devices.Select((d,i)=>i==0?d with{IpAddress="2001:db8::1"}:d).ToArray()};
        var connections=options.Plcs.Select(p=>p.S7).ToArray();string identity=options.StationId;
        EquipmentConnections.Apply(options,ipv6);
        Check(options.LineNumber==17&&EquipmentConnections.Current(options).Devices.SequenceEqual(ipv6.Devices),"Saved addresses/ports were not applied atomically at startup.");
        Check(options.StationId==identity&&options.Plcs.Select(p=>p.S7).SequenceEqual(connections)&&options.Plcs.All(p=>new Uri(p.EndpointUrl).Scheme=="s7"),"Applying IPs changed station identity or S7 CPU/DB settings.");
        return Task.CompletedTask;
    }
    public static async Task PersistenceAndRestart() {
        var f=new Fixture();var before=EquipmentConnections.Current(f.Options);
        var read=await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.GetEquipmentSettings),default);
        Check(read.Accepted&&read.EquipmentSettings is {Revision:0,CanSave:true}&&read.EquipmentSettings.Values.Devices.Length==8,"The editor did not expose all 5 PLCs and 3 printers.");
        var reply=await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SaveEquipmentSettings,EquipmentSettings:Values(f.Options),ExpectedSettingsRevision:0),default);
        Check(reply.Accepted&&f.Store.Saved?.Revision==1&&reply.EquipmentSettings?.RestartRequired==true,"The confirmed settings were not persisted.");
        Check(f.Options.LineNumber==3&&EquipmentConnections.Current(f.Options).Devices.SequenceEqual(before.Devices)&&reply.Snapshot.Configuration is {Changing:false,RestartRequired:true},"Saving changed active connections before a service restart.");
        Check(!f.State.TryReserveMarker(MarkerId.Roll)&&f.State.TryBeginLine(UnitKind.Roll) is null,"Production admission remained enabled after changing addresses.");
        Check(!(await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Start),default)).Accepted,"Start ignored pending connection settings.");
        var print=await f.Commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Print,MarkerId.Roll),default);
        Check(!print.Accepted&&print.Message.Contains("Перезапустите",StringComparison.Ordinal),"Manual commands ignored pending connection settings.");
        var wire=JsonSerializer.Deserialize<UiReply>(JsonSerializer.Serialize(reply,WireJson.Options),WireJson.Options)!;
        Check(wire.EquipmentSettings!.Values.Devices.SequenceEqual(reply.EquipmentSettings!.Values.Devices),"Equipment settings changed during IPC serialization.");
        Check(!JsonSerializer.Serialize(wire.EquipmentSettings,WireJson.Options).Contains("private-",StringComparison.Ordinal),"Connection credentials leaked into the editor or DB model.");
        var restarted=Options();EquipmentConnections.Apply(restarted,f.Store.Saved!.Values);var freshState=new RuntimeState(restarted);
        Check(restarted.LineNumber==17&&freshState.Snapshot().Configuration is {LineNumber:17,RestartRequired:false},"A restart did not apply persisted settings or clear the pending state.");
    }
    public static async Task ActiveEquipmentGuards() {
        foreach(string mode in new[]{"running","busy","prepared","line"}) {
            var f=new Fixture();IDisposable? operation=null;
            switch(mode){case "running":f.State.SetMarking(UnitKind.Roll,true);break;case "busy":f.State.Marker(MarkerId.Roll,v=>v with{Busy=true});break;
                case "prepared":f.State.Marker(MarkerId.PalletSide2,v=>v with{CanApply=true});break;case "line":f.State.SetMarking(UnitKind.Roll,true);operation=f.State.TryBeginLine(UnitKind.Roll);break;}
            try {
                Check(!(await f.Manager.ReadAsync(default)).CanSave,"An active station offered editable connection settings: "+mode);
                await Fails<InvalidOperationException>(()=>f.Manager.SaveAsync(Values(f.Options),0,default));
                Check(f.Store.Writes==0&&!f.State.ConfigurationBlocked,"Rejected editing touched the DB or left a pending change: "+mode);
            } finally{operation?.Dispose();}
        }
    }
    public static async Task InFlightWrite() {
        var f=new Fixture();var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Store.BeforeSave=async()=>{started.SetResult();await finish.Task;};
        var saving=f.Manager.SaveAsync(Values(f.Options),0,default);await started.Task;
        Check(f.State.Snapshot().Configuration?.Changing==true&&!f.State.TryReserveMarker(MarkerId.Roll)&&f.State.TryBeginLine(UnitKind.Pallet) is null,"A DB write did not reserve configuration admission.");
        f.State.SetMarking(UnitKind.Roll,true);
        Check(f.State.MarkingEnabled(UnitKind.Roll)&&!f.State.TryReserveMarker(MarkerId.Roll),
            "Changing the mode during configuration allowed printing.");
        finish.SetResult();var result=await saving;
        Check(result.RestartRequired&&f.State.Snapshot().Configuration is {Changing:false,RestartRequired:true},"The configuration write lease was not released into a safe pending state.");
    }
    public static async Task StaleEditor() {
        var f=new Fixture();f.Store.Saved=new(2,Values(f.Options),DateTimeOffset.UtcNow);
        var read=await f.Manager.ReadAsync(default);f.Store.Saved=f.Store.Saved with{Revision=3};
        await Fails<EquipmentSettingsConflictException>(()=>f.Manager.SaveAsync(Values(f.Options,18),read.Revision,default));
        Check(f.Store.Saved.Revision==3&&f.Store.Saved.Values.LineNumber==17&&!f.State.ConfigurationBlocked,"A stale editor overwrote a newer revision or forced an unrelated restart.");
    }
    public static async Task AmbiguousCommit() {
        foreach(bool committed in new[]{false,true}) {
            var f=new Fixture();f.Store.Fail=true;f.Store.CommitBeforeFailure=committed;
            await Fails<IOException>(()=>f.Manager.SaveAsync(Values(f.Options),0,default));
            Check(f.State.Snapshot().Configuration is {Changing:false,RestartRequired:true,Error:not null}&&f.Options.LineNumber==3,"An ambiguous DB acknowledgement allowed production with unknown settings.");
            Check((f.Store.Saved is not null)==committed,"The injected DB outcome was not exercised.");
            var restart=Options();if(f.Store.Saved is {} saved)EquipmentConnections.Apply(restart,saved.Values);
            Check(restart.LineNumber==(committed?17:3),"A restart did not resolve the authoritative DB outcome.");
        }
    }
    public static async Task ReadOnlyWithoutDatabase() {
        var options=Options();var state=new RuntimeState(options);
        var absent=new EquipmentSettingsManager(null,options,state);var empty=await absent.ReadAsync(default);
        Check(!empty.CanSave&&empty.Message is not null&&empty.Values.Devices.Length==8,"A missing database was hidden by in-memory persistence.");
        await Fails<InvalidOperationException>(()=>absent.SaveAsync(Values(options),0,default));
        var f=new Fixture();f.Store.SchemaMissing=true;var missing=await f.Manager.ReadAsync(default);
        Check(!missing.CanSave&&missing.Message!.Contains("схему",StringComparison.Ordinal),"A legacy schema was not explained to the operator.");
        await Fails<EquipmentSettingsSchemaException>(()=>f.Manager.SaveAsync(Values(f.Options),0,default));
        Check(!f.State.ConfigurationBlocked,"A known missing schema incorrectly claimed that settings may have been committed.");
    }
    private sealed class Fixture {
        public readonly EquipmentOptions Options=EquipmentSettingsChecks.Options();public readonly RuntimeState State;
        public readonly Store Store=new();public readonly EquipmentSettingsManager Manager;public readonly OperatorCommands Commands;
        public Fixture() {
            State=new(Options,new Clock(),new(false,false));State.SetDatabase(true);
            foreach(var p in Options.Plcs)State.Plc(p.Id,new(0,false,true,false,false,0,0,0,true,1,1),new(PlcExecutionState.Running,0,State.Clock.GetUtcNow(),null));
            Manager=new(Store,Options,State);Commands=new(State,new SimulationRepository(),[],options:Options,settings:Manager);
        }
    }
    private sealed class Store:IEquipmentSettingsStore {
        public StoredEquipmentSettings? Saved;public int Writes;public bool SchemaMissing,Fail,CommitBeforeFailure;public Func<Task>? BeforeSave;
        public Task<StoredEquipmentSettings?> ReadEquipmentSettingsAsync(CancellationToken ct){if(SchemaMissing)throw new EquipmentSettingsSchemaException();return Task.FromResult(Saved);}
        public async Task<StoredEquipmentSettings> SaveEquipmentSettingsAsync(EquipmentConnectionSettings values,long expectedRevision,CancellationToken ct) {
            if(SchemaMissing)throw new EquipmentSettingsSchemaException();
            if((Saved?.Revision??0)!=expectedRevision)throw new EquipmentSettingsConflictException();
            if(BeforeSave is not null)await BeforeSave();ct.ThrowIfCancellationRequested();
            if(Fail&&!CommitBeforeFailure)throw new IOException("Injected lost DB acknowledgement.");
            Saved=new(expectedRevision+1,values,DateTimeOffset.UtcNow);Writes++;
            if(Fail)throw new IOException("Injected lost commit acknowledgement.");return Saved;
        }
    }
    private sealed class Clock:TimeProvider {
        private readonly DateTimeOffset _utc=DateTimeOffset.UtcNow;
        public override long GetTimestamp()=>0;
        public override DateTimeOffset GetUtcNow()=>_utc;
    }
}
