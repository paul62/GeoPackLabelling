using System.Buffers.Binary;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class S7ProtocolChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static async Task Reject(Func<Task> run){try{await run();}catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or OperationCanceledException){return;}throw new Exception("Expected S7 rejection.");}
    public static async Task RevisionsAndTornStrings() {
        var memory=new S7Checks.Memory();await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
        bool changed=false;var shape=S7NativeCodec.Shape("HMI_STS");
        memory.ReadOverride=(offset,count)=>{
            if(changed||offset!=0||count!=S7NativeCodec.Shape("HMI_DIAG").Offset+S7NativeCodec.Shape("HMI_DIAG").Size)return null;
            changed=true;byte[] torn=memory.Data.AsSpan(offset,count).ToArray();
            int str=shape.Offset+shape.Fields.Single(f=>f.Name=="ProductCode").Offset;torn[str+1]=63;
            memory.Set(memory.Value("HMI_STS").With(("ReadRevision",4u)));
            memory.Set(memory.Value("HMI_DIAG").With(("ReadRevision",4u)));return torn;
        };
        var frame=await plc.ReadAsync(default);
        Check(changed&&frame.ProductCode=="Артикул-123"&&!memory.Aborted&&memory.Writes.Count==0,"Torn WSTRING was decoded before validating the revisions.");
        memory.ReadOverride=null;memory.Set(memory.Value("HMI_STS").With(("ReadRevision",5u)));
        await Reject(()=>plc.ReadAsync(default));Check(memory.Writes.Count==0,"Odd status caused a write.");
    }
    public static async Task StatusContractAndServiceOutputs() {
        foreach(var change in new[]{("ContractVersion",(object)2u),("ContractVersion",(object)3u),("CycleState",(object)(byte)255)}) {
            var memory=new S7Checks.Memory();await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
            memory.Set(memory.Value("HMI_STS").With(change));await Reject(()=>plc.ReadAsync(default));Check(memory.Writes.Count==0,"Bad S7 status was repaired by the PC.");
        }
        var data=new S7Checks.Memory();data.Set(data.Value("HMI_STS").With(("ServiceModeActive",true),("VacuumActive",true),("PadContact",true)));
        data.Set(data.Value("HMI_CMD").With(("ManualForward",true)));
        data.Set(data.Value("HMI_DIAG").With(("PcHeartbeatHealthy",true)));
        await using var live=new S7Transport(S7Checks.Options(),data);await live.ConnectAsync(default);var frame=await live.ReadAsync(default);
        Check(frame.ServiceModeActive&&frame.ServiceOutputs.Single(s=>s.Name=="Вакуум").Active&&frame.ServiceInputs.Single(s=>s.Name=="Подушка").Active,"Service did not expose the final output and input from the same snapshot.");
        Check(frame.ServiceOutputs.Single(s=>s.Name=="Вперёд") is {Active:false,Requested:true},
            "Service cannot release a held forward request after the valve switches to return.");
        Check(frame.PcHeartbeatHealthy==true,"PLC acknowledgement of the PC heartbeat did not come from HMI_DIAG.");
        Check(frame.CpuErrorActive is null&&frame.CpuRunActive is null,"Old diagnostic data asserted a known CPU LED state.");
        data.Set(data.Value("HMI_DIAG").With(("CpuErrorKnown",true),("CpuErrorActive",true),("CpuRunKnown",true),("CpuRunActive",true)));
        var active=await live.ReadAsync(default);
        Check(active.CpuErrorActive==true&&active.CpuRunActive==true,"The active CPU LEDs were lost.");
        data.Set(data.Value("HMI_DIAG").With(("CpuErrorActive",false)));
        Check((await live.ReadAsync(default)).CpuErrorActive==false,"A known inactive LED became unknown.");
    }
    public static async Task WinderAllocationTransport() {
        var options=S7Checks.Options();
        options.Role=PlcRole.RollLine;
        var data=new S7Checks.Memory();
        await using var plc=new S7Transport(options,data);
        await plc.ConnectAsync(default);
        var command=new PlcCommand(PlcCommandCode.AssignWinderCycle,49,12,7);
        await Reject(()=>plc.WriteAsync(command,default));
        Check(data.Writes.Count==0,"A number was sent to a legacy line.");
        data.Set(data.Value("HMI_STS").With(("ContractVersion",5u),("PrintPermitSequence",38u),("ActiveJobSequence",12u),
            ("MachinePermit",true),("RequestSequence",0u),("ApplyRequestSequence",0u)));
        data.Set(data.Value("HMI_DIAG").With(("InterfaceVersion",5u)));
        var frame=await plc.ReadAsync(default);
        Check(frame is {ContractVersion:5,WinderSession:38,WinderOffer:12,WinderOfferActive:true}&&frame.RequestSequence==0,
            "The winder's offer was not decoded from the version 5 frame.");
        await plc.WriteAsync(command,default);
        var assigned=data.Value("HMI_CMD");
        Check(assigned.Get<byte>("CommandCode")==7&&assigned.Get<uint>("JobSequence")==49&&
              assigned.Get<uint>("RequestSequence")==12&&data.Writes.Count==3,
              "The native allocation command did not commit the number with its offer.");
        var retry=new PlcCommand(PlcCommandCode.ReofferWinderCycle,49,12,7);
        await Reject(()=>plc.WriteAsync(retry,default));
        Check(data.Writes.Count==3,"A reoffer command reached a version 5 winder.");
        data.Set(data.Value("HMI_STS").With(("ContractVersion",6u),("RequestSequence",49u),("ApplyRequestSequence",49u)));
        data.Set(data.Value("HMI_DIAG").With(("InterfaceVersion",6u)));
        Check((await plc.ReadAsync(default)) is {ContractVersion:6,WinderOffer:12,RequestSequence:49,ApplyRequestSequence:49},
            "The existing offer could not be decoded from the version 6 winder.");
        await plc.WriteAsync(retry,default);
        var reoffer=data.Value("HMI_CMD");
        Check(reoffer.Get<byte>("CommandCode")==8&&reoffer.Get<uint>("JobSequence")==49&&
              reoffer.Get<uint>("RequestSequence")==12&&data.Writes.Count==6,
              "The native reoffer command did not carry the existing cycle and offer.");
    }
    public static async Task SettingsGuardsAndFailures() {
        foreach(string fault in new[]{"busy","output","manual","epoch","revision","watchdog"}) {
            var data=new S7Checks.Memory();await using var plc=new S7Transport(S7Checks.Options(),data);await plc.ConnectAsync(default);
            var settings=await plc.ReadLabellerSettingsAsync(default);
            if(fault=="busy")data.Set(data.Value("HMI_STS").With(("Busy",true)));
            if(fault=="output")data.Set(data.Value("HMI_STS").With(("ForwardActive",true)));
            if(fault=="manual")data.Set(data.Value("HMI_CMD").With(("ManualBack",true)));
            if(fault=="revision")data.Set(data.Value("HMI_SET").With(("SetRevision",4u)));
            if(fault=="watchdog")settings=settings.With(("PcWatchdogEnabled",false));
            await Reject(()=>plc.WriteLabellerSettingsAsync(settings,2,fault=="epoch"?8u:7u,default));
            Check(data.Writes.Count==0,"Unsafe/stale settings reached the PLC: "+fault);
        }
        for(int phase=1;phase<=3;phase++) {
            var data=new S7Checks.Memory{FailWrite=phase};await using var plc=new S7Transport(S7Checks.Options(),data);await plc.ConnectAsync(default);
            var settings=await plc.ReadLabellerSettingsAsync(default);await Reject(()=>plc.WriteLabellerSettingsAsync(settings,2,7,default));
            Check(data.Writes.Count==phase&&data.Aborted,"Settings commit continued after a failed phase.");
        }
    }
    public static async Task CommandGuardsCancellationAndRollover() {
        foreach(var command in new[]{new PlcCommand(PlcCommandCode.Apply,0,ExpectedRunEpoch:7),new(PlcCommandCode.Apply,42),new(PlcCommandCode.Complete,42,ExpectedRunEpoch:7)}) {
            var data=new S7Checks.Memory();await using var plc=new S7Transport(S7Checks.Options(),data);await plc.ConnectAsync(default);
            await Reject(()=>plc.WriteAsync(command,default));Check(data.Writes.Count==0,"Invalid command reached native S7.");
        }
        var wrap=new S7Checks.Memory();wrap.Set(wrap.Value("HMI_CMD").With(("CommandRevision",uint.MaxValue-1)));
        await using(var plc=new S7Transport(S7Checks.Options(),wrap)) {await plc.ConnectAsync(default);await plc.WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),default);}
        Check(BinaryPrimitives.ReadUInt32BigEndian(wrap.Writes[0].Bytes)==uint.MaxValue&&BinaryPrimitives.ReadUInt32BigEndian(wrap.Writes[2].Bytes)==0,"S7 command revision wrap changed.");
        var cancelled=new S7Checks.Memory();using var stop=new CancellationTokenSource();
        await using var client=new S7Transport(S7Checks.Options(),cancelled);await client.ConnectAsync(default);
        cancelled.AfterWrite=()=>stop.Cancel();await Reject(()=>client.WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),stop.Token));
        Check(cancelled.Writes.Count==1&&cancelled.Aborted,"Cancellation committed a partial S7 command.");
        for(int phase=1;phase<=3;phase++) {
            var data=new S7Checks.Memory{FailWrite=phase};await using var transport=new S7Transport(S7Checks.Options(),data);
            await transport.ConnectAsync(default);
            bool commitStarted=false;
            await Reject(()=>transport.WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),()=>commitStarted=true,default));
            Check(commitStarted==(phase==3)&&data.Writes.Count==phase,"S7 reported a possible commit at the wrong write phase.");
        }
    }
    public static async Task ManualGuardsAndConfiguration() {
        var data=new S7Checks.Memory();await using var plc=new S7Transport(S7Checks.Options(),data);await plc.ConnectAsync(default);
        await Reject(()=>plc.SetServiceOutputAsync("Вакуум",true,default));Check(data.BitWrites==0,"Manual ON was accepted outside service mode.");
        await plc.SetServiceOutputAsync("Вакуум",false,default);Check(data.BitWrites==1,"Manual OFF could not clear a request.");
        string[] requests=["ManualBlow","ManualVacuum","ManualForward","ManualBack"];
        data.Set(data.Value("HMI_CMD").With(requests.Select(name=>(name,(object)true)).ToArray()));
        await plc.WriteAsync(new(PlcCommandCode.Reset,1,ExpectedRunEpoch:7),default);
        var cleared=data.Value("HMI_CMD");
        Check(requests.All(name=>!cleared.Get<bool>(name))&&cleared.Get<byte>("CommandCode")==3,
            "Reset did not release latched manual output requests.");
        data.Set(data.Value("HMI_STS").With(("ServiceModeActive",true)));
        data.Set(cleared.With(("ManualBlow",true),("ManualVacuum",true),("ManualBack",true)));
        await plc.SetServiceOutputAsync("Вперёд",true,default);
        var down=data.Value("HMI_CMD");
        Check(down.Get<bool>("ManualForward")&&!down.Get<bool>("ManualBack")&&!down.Get<bool>("ManualBlow")&&down.Get<bool>("ManualVacuum"),
            "Service descent did not clear upward hold and air assist requests.");
        data.Set(down.With(("ManualBlow",true)));
        await plc.SetServiceOutputAsync("Назад",true,default);
        var up=data.Value("HMI_CMD");
        Check(up.Get<bool>("ManualBack")&&!up.Get<bool>("ManualForward")&&!up.Get<bool>("ManualVacuum")&&up.Get<bool>("ManualBlow"),
            "Service return did not clear descent and vacuum requests.");
        foreach(string endpoint in new[]{"opc.tcp://127.0.0.1:4840","s7://127.0.0.1:102/path","s7://0.0.0.0:102"}) {
            var options=S7Checks.Options();options.EndpointUrl=endpoint;await Reject(()=>{options.ValidateConnection();return Task.CompletedTask;});
        }
        var old=S7Checks.Options();old.Protocol="OpcUa";await Reject(()=>{old.ValidateConnection();return Task.CompletedTask;});
    }
}

