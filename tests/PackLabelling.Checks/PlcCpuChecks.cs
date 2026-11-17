using PackLabelling.Contracts;
using PackLabelling.Infrastructure;

internal static class PlcCpuChecks {
    public static async Task IndependentCpuMode() {
        var memory=new S7Checks.Memory{CpuCode=8};memory.Set(memory.Value("HMI_STS").With(("ProgramRunning",false)));
        await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
        if(plc.CpuStatus.Mode!=PlcCpuMode.Run)throw new Exception("CPU RUN was inferred from the FB execution flag.");
        var view=new PlcView("line",PlcRole.RollLine,true,DateTimeOffset.UtcNow,null,Cpu:plc.CpuStatus);
        if(PlcCpuText.Display(view,true,DateTimeOffset.UtcNow)!="ЦПУ: RUN"||DeviceAvailabilityText.Plc(view.Communication)!="НЕТ СВЯЗИ")throw new Exception("CPU RUN and a missing application link were merged.");
        memory.CpuCode=4;await plc.PollCpuStatusAsync(default);
        if(plc.CpuStatus.Mode!=PlcCpuMode.Stop)throw new Exception("Physical STOP was not read.");
        memory.CpuCode=0;await plc.PollCpuStatusAsync(default);
        if(plc.CpuStatus.Mode!=PlcCpuMode.Unknown||memory.Aborted)throw new Exception("An unknown CPU response became STOP or broke DB communication.");
        if(PlcCpuText.CurrentMode(view,false,DateTimeOffset.UtcNow)!=PlcCpuMode.Unknown||PlcCpuText.CurrentMode(view,true,DateTimeOffset.UtcNow.AddSeconds(6))!=PlcCpuMode.Unknown)throw new Exception("Offline/stale CPU mode was presented as current.");
        foreach(var status in Enum.GetValues<PlcCommunicationState>().Where(s=>s!=PlcCommunicationState.Running))
            if(DeviceAvailabilityText.Plc(status)!="НЕТ СВЯЗИ")throw new Exception("A disconnected status still displayed protocol/CPU implementation details.");
        var wrongDb=new S7Checks.Memory{CpuCode=8};wrongDb.Data[0]^=1;
        await using var wrong=new S7Transport(S7Checks.Options(),wrongDb);
        bool rejected=false;try{await wrong.ConnectAsync(default);}catch(InvalidDataException){rejected=true;}
        if(!rejected||wrong.CpuStatus.Mode!=PlcCpuMode.Run||wrongDb.Writes.Count!=0)throw new Exception("Wrong DB erased the independently read CPU mode or caused a write.");
    }
}
