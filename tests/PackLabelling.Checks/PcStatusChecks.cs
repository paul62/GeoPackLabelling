using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;
internal static class PcStatusChecks {
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    public static async Task IndependentCommit() {
        var memory=new S7Checks.Memory();var before=memory.Value("HMI_CMD").With(("ManualVacuum",true),("CommandCode",(byte)3),("JobSequence",42u));memory.Set(before);
        await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
        await plc.PublishPcStatusAsync(new(55,7,false,true),default);
        var after=memory.Value("HMI_CMD");
        Check(after.Get<uint>("PcStateRevision")==2&&after.Get<uint>("PcHeartbeat")==55&&after.Get<uint>("PcRunEpoch")==7&&!after.Get<bool>("PcMarkingEnabled")&&after.Get<bool>("PcAutomaticEnabled"),"PC status was not committed coherently.");
        foreach(string field in new[]{"CommandRevision","ContractToken","CommandCode","JobSequence","RequestSequence","RunEpoch","ManualBlow","ManualVacuum","ManualForward","ManualBack"})Check(Equals(before.Fields[field],after.Fields[field]),"Heartbeat rewrote a command or manual bit: "+field);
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
            bool failed=false;try{await plc.PublishPcStatusAsync(new(1,7,true,false),default);}catch(IOException){failed=true;}
            Check(failed&&memory.Aborted&&memory.Writes.Count==phase,"Failed PC status was retried or committed.");
        }
        var primary=new S7Checks.Memory{SecondDb=new S7Checks.Memory()};var options=S7Checks.Options();options.Role=PlcRole.PalletLine;options.S7.PalletSide2DbNumber=101;
        await using var areas=new S7Transport(options,primary);await areas.ConnectAsync(default);
        await areas.PublishPcStatusAsync(new(1,7,true,false,1),default);
        Check(primary.Writes.Count==0&&primary.SecondDb.Writes.Count==4,"Side-2 heartbeat modified the primary DB.");
        bool rejected=false;try{await areas.PublishPcStatusAsync(new(2,8,true,false),default);}catch(IOException){rejected=true;}
        Check(rejected&&primary.Writes.Count==0,"A stale RUN epoch received PC status.");
    }
    public static Task ModeProjection() {
        var state=new RuntimeState(new(),marking:new(false,true));
        Check(!state.PcStatus(PlcRole.RollLine,1,7).MarkingEnabled&&state.PcStatus(PlcRole.PalletSide2Applicator,1,7).MarkingEnabled,"Group mode reached the wrong applicator.");
        Check(!state.PcStatus(PlcRole.PalletLine,1,7).AutomaticEnabled,"A paused service advertised automatic readiness.");
        state.SetDatabase(true);state.SetRunning(true);
        Check(state.PcStatus(PlcRole.PalletLine,2,7).AutomaticEnabled,"Running state was not transmitted.");
        state.SetRunning(false);Check(!state.PcStatus(PlcRole.PalletLine,3,7).AutomaticEnabled,"Pause left automatic admission true.");
        return Task.CompletedTask;
    }
}
