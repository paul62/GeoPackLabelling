using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
internal static class PcStatusChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task IndependentCommit() {
        var memory=new S7Checks.Memory();var before=memory.Value("HMI_CMD").With(("ManualVacuum",true),("CommandCode",(byte)3),("JobSequence",42u),("PcAutomaticEnabled",true),("PcPrinterManaged",true),("PcPrinterReady",true));memory.Set(before);
        await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
        await plc.PublishPcStatusAsync(new(55,7,true),default);
        var after=memory.Value("HMI_CMD");
        Check(after.Get<uint>("PcStateRevision")==2&&after.Get<uint>("PcHeartbeat")==55&&after.Get<uint>("PcRunEpoch")==7&&after.Get<bool>("PcMarkingEnabled")&&!after.Get<bool>("PcAutomaticEnabled")&&!after.Get<bool>("PcPrinterManaged")&&!after.Get<bool>("PcPrinterReady"),"PC status was not committed coherently.");
        foreach(string field in new[]{"CommandRevision","ContractToken","CommandCode","JobSequence","RequestSequence","RunEpoch"})Check(Equals(before.Fields[field],after.Fields[field]),"Heartbeat rewrote a production command: "+field);
        Check(!after.Get<bool>("ManualBlow")&&!after.Get<bool>("ManualVacuum")&&!after.Get<bool>("ManualForward")&&!after.Get<bool>("ManualBack"),
            "Enabling automatic marking left a queued manual output.");
        Check(memory.Writes.Select(x=>x.Offset).SequenceEqual(new[]{98,92,102,98}),"PC state wrote outside its own fields.");
        await plc.WriteAsync(new(PlcCommandCode.Reset,43,ExpectedRunEpoch:7),default);
        Check(memory.Value("HMI_CMD").Get<uint>("PcHeartbeat")==55&&memory.Value("HMI_CMD").Get<uint>("PcStateRevision")==2,"Mechanical command corrupted PC status.");
        memory.Set(memory.Value("HMI_STS").With(("Fault",true),("FaultCode",(ushort)16)));
        var fault=await plc.ReadAsync(default);
        Check(fault.FaultCode==ApplicatorFault.PcHeartbeatLost&&new PlcFaultException("app",fault.FaultCode).Message.Contains("Нет связи с ПК маркировки",StringComparison.Ordinal),"PC communication alarm lost its operator message.");
    }
    public static async Task FailuresAndAreas() {
        for(int phase=1;phase<=4;phase++) {
            var memory=new S7Checks.Memory{FailWrite=phase};await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
            bool failed=false;try{await plc.PublishPcStatusAsync(new(1,7,true),default);}catch(IOException){failed=true;}
            Check(failed&&memory.Aborted&&memory.Writes.Count==phase,"Failed PC status was retried or committed.");
        }
        var primary=new S7Checks.Memory{SecondDb=new S7Checks.Memory()};var options=S7Checks.Options();options.Role=PlcRole.PalletLine;options.S7.PalletSide2DbNumber=101;
        await using var areas=new S7Transport(options,primary);await areas.ConnectAsync(default);
        await areas.PublishPcStatusAsync(new(1,7,true,1),default);
        Check(primary.Writes.Count==0&&primary.SecondDb.Writes.Count==4,"Side-2 heartbeat modified the primary DB.");
        bool rejected=false;try{await areas.PublishPcStatusAsync(new(2,8,true),default);}catch(IOException){rejected=true;}
        Check(rejected&&primary.Writes.Count==0,"A stale RUN epoch received PC status.");
    }
    public static async Task WinderApplySequence() {
        var memory=new S7Checks.Memory();
        var options=S7Checks.Options();options.Role=PlcRole.RollLine;
        var status=memory.Value("HMI_STS").With(("Request",true),("RequestSequence",40u),("ApplyRequest",true),("ApplyRequestSequence",0u));
        memory.Set(status);
        await using var plc=new S7Transport(options,memory);
        await plc.ConnectAsync(default);
        Check((await plc.ReadAsync(default)).ApplyRequestSequence==40,"A zero apply sequence did not inherit the held preparation request.");
        memory.Set(status.With(("ApplyRequestSequence",41u)));
        Check((await plc.ReadAsync(default)).ApplyRequestSequence==41,"A mismatched explicit sequence was overwritten.");
        memory.Set(status.With(("Request",false)));
        Check((await plc.ReadAsync(default)).ApplyRequestSequence==0,"A missing preparation request borrowed a stale sequence.");
    }
    public static Task ModeProjection() {
        var options=new EquipmentOptions{Simulation=true,Plcs=[new(){Id="pallet",Role=PlcRole.PalletLine}]};
        var state=new RuntimeState(options,marking:new(false,true));
        Check(!state.PcStatus(PlcRole.RollLine,1,7).MarkingEnabled&&state.PcStatus(PlcRole.PalletSide2Applicator,1,7).MarkingEnabled,"Group mode reached the wrong applicator.");
        Check(!state.Snapshot().Marking!.PalletAutomaticReady,"Startup advertised automatic readiness without operator confirmation.");
        state.SetDatabase(true);state.Plc("pallet",new(0,false,true,false,false,0,0,0,true,1,7),new(PlcExecutionState.Running,state.Clock.GetTimestamp(),state.Clock.GetUtcNow(),null));
        state.SetMarking(UnitKind.Pallet,false);state.SetMarking(UnitKind.Pallet,true);
        Check(state.Snapshot().Marking is {PalletAutomaticReady:true,RollAutomaticReady:false},"Checkboxes did not control admission independently.");
        state.SetMarking(UnitKind.Pallet,false);Check(!state.PcStatus(PlcRole.PalletLine,3,7).MarkingEnabled,"Disabled marking left automatic admission true.");
        return Task.CompletedTask;
    }
}
