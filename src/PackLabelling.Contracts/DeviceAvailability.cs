namespace PackLabelling.Contracts;

public enum DeviceProbeStatus { Unknown, Reachable, Unreachable, ProbeError, NotConfigured }
public enum PlcCommunicationState { NoConnection, Checking, ProtocolError, ProbeError, AwaitingHeartbeat, Running, Stopped, HeartbeatLost, NotConfigured }
public sealed record DeviceAvailabilityView(NetworkDeviceKind Kind,string Id,string Endpoint,string Method,DeviceProbeStatus Status,
    DateTimeOffset? CheckedUtc=null,DateTimeOffset? LastSuccessUtc=null,long? RoundTripMs=null,string? Error=null);
public static class DeviceAvailabilityText {
    public static string Details(DeviceAvailabilityView? view)=>view is null?"Проверка доступности отключена":
        $"{view.Endpoint} · {view.Method}\nПроверено: {view.CheckedUtc?.ToLocalTime():dd.MM.yyyy HH:mm:ss}\nПоследний ответ: {view.LastSuccessUtc?.ToLocalTime():dd.MM.yyyy HH:mm:ss}\nВремя ответа: {view.RoundTripMs?.ToString()??"—"} мс"+
        (view.Error is {} error?"\n"+error:"");
    public static string Status(DeviceProbeStatus status)=>status switch {
        DeviceProbeStatus.Reachable=>"На связи",DeviceProbeStatus.Unreachable=>"Нет связи",DeviceProbeStatus.ProbeError=>"Ошибка проверки",
        DeviceProbeStatus.NotConfigured=>"Не настроен",_=>"Проверка связи"
    };
    public static string Plc(PlcCommunicationState status)=>status switch {
        PlcCommunicationState.Running=>"Работа",PlcCommunicationState.ProtocolError=>"Ошибка протокола",PlcCommunicationState.ProbeError=>"Ошибка проверки",
        PlcCommunicationState.Checking=>"Проверка связи",PlcCommunicationState.AwaitingHeartbeat=>"Проверка RUN",PlcCommunicationState.HeartbeatLost=>"Нет heartbeat",
        PlcCommunicationState.Stopped=>"ПЛК STOP",PlcCommunicationState.NotConfigured=>"Не настроен",_=>"Нет связи"
    };
}
