namespace PackLabelling.Contracts;

public enum DeviceProbeStatus { Unknown, Reachable, Unreachable, ProbeError, NotConfigured }
public enum PlcCommunicationState { NoConnection, Checking, ProtocolError, ProbeError, AwaitingHeartbeat, Running, Stopped, HeartbeatLost, NotConfigured }
public sealed record DeviceAvailabilityView(NetworkDeviceKind Kind,string Id,string Endpoint,string Method,DeviceProbeStatus Status,
    DateTimeOffset? CheckedUtc=null,DateTimeOffset? LastSuccessUtc=null,long? RoundTripMs=null,string? Error=null);
public static class DeviceAvailabilityText {
    public static string Role(PlcRole role)=>role switch {
        PlcRole.RollLine=>"ПЛК намотчика",
        PlcRole.PalletLine=>"ПЛК паллетайзера",
        PlcRole.PalletSide2Line=>"ПЛК паллетайзера · сторона 2",
        PlcRole.RollApplicator=>"ПЛК аппликатора рулона",
        PlcRole.PalletSide1Applicator=>"ПЛК аппликатора поддона · сторона 1",
        PlcRole.PalletSide2Applicator=>"ПЛК аппликатора поддона · сторона 2",
        _=>role.ToString()
    };
    public static string Details(DeviceAvailabilityView? view)=>view is null?"Проверка доступности отключена":
        $"{view.Endpoint} · {view.Method}\nПроверено: {view.CheckedUtc?.ToLocalTime():dd.MM.yyyy HH:mm:ss}\nПоследний ответ: {view.LastSuccessUtc?.ToLocalTime():dd.MM.yyyy HH:mm:ss}\nВремя ответа: {view.RoundTripMs?.ToString()??"—"} мс"+
        (view.Error is {} error?"\n"+error:"");
    public static string Status(DeviceProbeStatus status)=>status==DeviceProbeStatus.Reachable?"НА СВЯЗИ":"НЕТ СВЯЗИ";
    public static string Plc(PlcCommunicationState status)=>status switch {
        PlcCommunicationState.Running=>"НА СВЯЗИ",
        PlcCommunicationState.ProtocolError or PlcCommunicationState.Stopped or PlcCommunicationState.HeartbeatLost=>"ОШИБКА СВЯЗИ",
        PlcCommunicationState.AwaitingHeartbeat=>"ПРОВЕРКА СВЯЗИ",
        _=>"НЕТ СВЯЗИ"
    };
    public static string Execution(PlcExecutionState state)=>Plc(state switch {
        PlcExecutionState.Running=>PlcCommunicationState.Running,PlcExecutionState.Stopped=>PlcCommunicationState.Stopped,
        PlcExecutionState.HeartbeatLost=>PlcCommunicationState.HeartbeatLost,PlcExecutionState.ProtocolError=>PlcCommunicationState.ProtocolError,
        PlcExecutionState.AwaitingHeartbeat=>PlcCommunicationState.AwaitingHeartbeat,_=>PlcCommunicationState.NoConnection});
}
