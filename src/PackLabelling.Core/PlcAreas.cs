using PackLabelling.Contracts;

namespace PackLabelling.Core;

public static class PlcAreas {
    public static string RequestKey(PlcOptions line,PlcFrame frame,uint sequence)=>
        line.Role==PlcRole.RollLine&&frame.UsesAllocatedWinderCycle
            ?$"{line.Id}/{line.SequenceEpoch}/pc/{sequence}"
            :$"{line.Id}/{line.SequenceEpoch}/{sequence}";

    public static string WinderOfferKey(PlcOptions line,PlcFrame frame)=>
        $"{line.Id}/{line.SequenceEpoch}/{frame.WinderSession}/{frame.WinderOffer}";
    public static string WinderUnit(PlcOptions line,PlcFrame frame)=>
        LineWorker.RollIdentity(line,frame)+"/"+frame.ProductCode.Trim();

    public static string SecondId(string physicalId)=>physicalId+"/side-2";
    public static bool HasSecond(PlcOptions plc)=>plc.Role==PlcRole.PalletLine&&plc.S7.PalletSide2DbNumber.HasValue;
    public static IEnumerable<PlcOptions> Expand(IEnumerable<PlcOptions> physical) {
        foreach(var plc in physical) {
            yield return plc;
            if(HasSecond(plc))yield return new(){Id=SecondId(plc.Id),Role=PlcRole.PalletSide2Line,
                EndpointUrl=plc.EndpointUrl,Protocol=plc.Protocol,PollMs=plc.PollMs,IoTimeoutMs=plc.IoTimeoutMs,
                ConnectTimeoutMs=plc.ConnectTimeoutMs,SnapshotAttempts=plc.SnapshotAttempts,HeartbeatTimeoutMs=plc.HeartbeatTimeoutMs,
                SequenceEpoch=plc.SequenceEpoch,NumberFormat=plc.NumberFormat,
                S7=new(){Cpu=plc.S7.Cpu,Rack=plc.S7.Rack,Slot=plc.S7.Slot,DbNumber=plc.S7.PalletSide2DbNumber!.Value,
                    CpuRunCodes=plc.S7.CpuRunCodes,CpuStopCodes=plc.S7.CpuStopCodes,CpuStartupCodes=plc.S7.CpuStartupCodes}};
        }
    }
    public static MarkerId Marker(PlcRole role)=>role switch {
        PlcRole.RollLine=>MarkerId.Roll,PlcRole.PalletLine=>MarkerId.PalletSide1,PlcRole.PalletSide2Line=>MarkerId.PalletSide2,
        _=>throw new ArgumentException("ПЛК не является каналом линии.")
    };
}
