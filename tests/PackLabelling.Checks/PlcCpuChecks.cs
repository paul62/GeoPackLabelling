using PackLabelling.Contracts;
using PackLabelling.Infrastructure;
using PackLabelling.Core;

internal static class PlcCpuChecks {
    public static async Task IndependentCpuMode() {
        var memory=new S7Checks.Memory{CpuCode=8};memory.Set(memory.Value("HMI_STS").With(("ProgramRunning",false)));
        await using var plc=new S7Transport(S7Checks.Options(),memory);await plc.ConnectAsync(default);
        if(plc.CpuStatus.Mode!=PlcCpuMode.Run||plc.CpuStatus.ResponseCode!=8)throw new Exception("CPU RUN was inferred from the FB execution flag or lost its diagnostic code.");
        var view=new PlcView("line",PlcRole.RollLine,true,DateTimeOffset.UtcNow,null,Cpu:plc.CpuStatus);
        if(PlcCpuText.Display(view,true,DateTimeOffset.UtcNow)!="ЦПУ: RUN"||DeviceAvailabilityText.Plc(view.Communication)!="НЕТ СВЯЗИ")throw new Exception("CPU RUN and a missing application link were merged.");
        foreach(byte stopCode in new byte[]{3,4}) {
            memory.CpuCode=stopCode;await plc.PollCpuStatusAsync(default);
            if(plc.CpuStatus.Mode!=PlcCpuMode.Stop||plc.CpuStatus.ResponseCode!=stopCode)
                throw new Exception($"Physical STOP code {stopCode} was not read.");
        }
        memory.CpuCode=0;await plc.PollCpuStatusAsync(default);
        if(plc.CpuStatus.Mode!=PlcCpuMode.Unknown||memory.Aborted)throw new Exception("An unknown CPU response became STOP or broke DB communication.");
        if(PlcCpuText.CurrentMode(view,false,DateTimeOffset.UtcNow)!=PlcCpuMode.Unknown||PlcCpuText.CurrentMode(view,true,DateTimeOffset.UtcNow.AddSeconds(6))!=PlcCpuMode.Unknown)throw new Exception("Offline/stale CPU mode was presented as current.");
        var now=DateTimeOffset.UtcNow;
        var ledView=view with {Execution=PlcExecutionState.Running,Cpu=null,Exchange=new(null,null,null,null,[],CpuRunActive:true)};
        if(PlcCpuText.CurrentMode(ledView,true,now)!=PlcCpuMode.Run||
            PlcCpuText.CurrentMode(ledView with {Cpu=new(PlcCpuMode.Stop,now)},true,now)!=PlcCpuMode.Stop||
            PlcCpuText.CurrentMode(ledView with {Cpu=new(PlcCpuMode.Unknown,now,ResponseCode:6)},true,now)!=PlcCpuMode.Unknown||
            PlcCpuText.CurrentMode(ledView with {Execution=PlcExecutionState.HeartbeatLost},true,now)!=PlcCpuMode.Unknown)
            throw new Exception("The RUN LED must back up mode detection without overriding STOP or surviving a lost heartbeat.");
        var configured=S7Checks.Options();
        configured.S7.CpuRunCodes="0x11, 18";
        configured.S7.CpuStopCodes="0x1F";
        configured.S7.CpuStartupCodes="5";
        var customMemory=new S7Checks.Memory{CpuCode=17};
        await using var custom=new S7Transport(configured,customMemory);await custom.ConnectAsync(default);
        foreach(var (code,mode) in new (byte,PlcCpuMode)[]{
            (17,PlcCpuMode.Run),(18,PlcCpuMode.Run),(31,PlcCpuMode.Stop),(5,PlcCpuMode.Startup),(8,PlcCpuMode.Unknown)}) {
            customMemory.CpuCode=code;await custom.PollCpuStatusAsync(default);
            if(custom.CpuStatus.Mode!=mode||custom.CpuStatus.ResponseCode!=code)
                throw new Exception($"The configured CPU mode for code {code} was ignored.");
        }
        foreach(var status in Enum.GetValues<PlcCommunicationState>()) {
            string expected=status switch {
                PlcCommunicationState.Running=>"НА СВЯЗИ",
                PlcCommunicationState.ProtocolError or PlcCommunicationState.Stopped or PlcCommunicationState.HeartbeatLost=>"ОШИБКА СВЯЗИ",
                PlcCommunicationState.AwaitingHeartbeat=>"ПРОВЕРКА СВЯЗИ",_=>"НЕТ СВЯЗИ"};
            if(DeviceAvailabilityText.Plc(status)!=expected)throw new Exception("Protocol failures were confused with absent communication.");
        }
        var wrongDb=new S7Checks.Memory{CpuCode=8};wrongDb.Data[0]^=1;
        var options=S7Checks.Options();var trace=new PlcTraceBuffer([options],TimeProvider.System);
        await using var wrong=new S7Transport(options,wrongDb,trace);
        bool rejected=false;try{await wrong.ConnectAsync(default);}catch(InvalidDataException ex){rejected=ex.Message.Contains("DB100",StringComparison.Ordinal)&&ex.Message.Contains(Convert.ToHexString(S7NativeCodec.ExpectedHeader()),StringComparison.Ordinal);}
        if(!rejected||wrong.CpuStatus.Mode!=PlcCpuMode.Run||wrongDb.Writes.Count!=0)throw new Exception("Wrong DB erased the independently read CPU mode or caused a write.");
        if(!trace.Read(options.Id,null,0).Entries.Any(entry=>entry.Direction==PlcTraceDirection.Rx&&entry.Hex==Convert.ToHexString(wrongDb.Data.AsSpan(0,28))))
            throw new Exception("The failing DB header was discarded before it could be inspected.");
    }
    public static Task TransitionsAndProtocolFailure() {
        var state=new RuntimeState(new(){Plcs=[new(){Id="line",Role=PlcRole.RollLine}]});
        var run=new PlcCpuStatus(PlcCpuMode.Run,DateTimeOffset.UtcNow,ResponseCode:8);
        state.PlcCpu("line",run);int entries=state.Snapshot().Journal.Length;
        if(entries!=0)throw new Exception("The first UNKNOWN to RUN transition entered the operator journal.");
        state.PlcCpu("line",run with{ReadUtc=DateTimeOffset.UtcNow.AddSeconds(1)});
        if(state.Snapshot().Journal.Length!=entries)throw new Exception("CPU poll spammed the journal.");
        state.Plc("line",null,error:"Invalid DB header",protocolError:true);
        var view=state.Snapshot().Plcs.Single();
        if(view.Communication!=PlcCommunicationState.ProtocolError||view.CanCommand||view.Cpu?.Mode!=PlcCpuMode.Run)
            throw new Exception("A protocol error required ping or changed the physical CPU mode.");
        state.PlcCpu("line",new(PlcCpuMode.Stop,DateTimeOffset.UtcNow,ResponseCode:4));
        var entry=state.Snapshot().Journal.First();
        if(!entry.Message.Contains("Run → Stop")||!entry.Message.Contains("0x04"))throw new Exception("CPU flicker cannot be diagnosed from the transition journal.");
        state.Plc("line",null,error:"Socket closed");
        view=state.Snapshot().Plcs.Single();
        if(view.Execution!=PlcExecutionState.NoConnection||DeviceAvailabilityText.Plc(view.Communication)!="НЕТ СВЯЗИ")throw new Exception("Disconnect retained protocol error classification.");
        return Task.CompletedTask;
    }
}
