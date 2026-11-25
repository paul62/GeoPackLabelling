using PackLabelling.Infrastructure;

internal static class S7TestData {
    internal static LabellerUdtValue Default(string name) {
        var structure=S7NativeCodec.Shape(name);
        var fields=structure.Fields.ToDictionary(f=>f.Name,f=>(object)(f.SclType switch {
            "Bool"=>(object)false,"USInt"=>(byte)0,"UInt"=>(ushort)0,"DInt"=>0,"UDInt"=>0u,"WString[64]"=>"",_=>throw new Exception()
        }));
        var value=new LabellerUdtValue(name,fields);
        return name switch {
            "HMI_STS"=>value.With(("ContractVersion",4u),("ReadRevision",2u),("ProgramRunning",true),("Heartbeat",8u),("RunEpoch",7u),
                ("ProductCode","Артикул-123"),("HomePosition",true),("Ready",true)),
            "HMI_DIAG"=>value.With(("InterfaceVersion",4u),("ReadRevision",2u),("SettingsValid",true)),
            "HMI_CMD"=>value.With(("CommandRevision",6u),("PcHeartbeat",123u)),
            "HMI_SET"=>value.With(("SetRevision",2u),("BlowLead_ms",100),("PrintTimeout_ms",15000),("LabelArrivalTimeout_ms",1000),
                ("AwaitApplyTimeout_ms",120000),("ForwardTimeout_ms",5000),("ReturnTimeout_ms",5000),("LabelReleaseDelay_ms",300),
                ("ManualMaxOn_ms",1000),("PcWatchdogTimeout_ms",3000),("PcWatchdogEnabled",true)),_=>value
        };
    }
}

