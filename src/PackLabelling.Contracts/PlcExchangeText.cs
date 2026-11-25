using System.Globalization;
namespace PackLabelling.Contracts;

public static class PlcExchangeText {
    public static string ReplyAge(PlcView? plc,DateTimeOffset now)=>plc is null||plc.LastSeen==DateTimeOffset.MinValue?"Ответ ПЛК: ещё не получен":
        "Ответ ПЛК: "+Math.Max(0,(now-plc.LastSeen).TotalSeconds).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+" с назад";
    public static string Counters(PlcView? plc,bool online)=>!online||plc?.CanCommand!=true?"HEARTBEAT: —":
        "HB ПЛК: "+(plc.Heartbeat?.ToString()??"—")+" · ПК: "+(plc.Exchange?.PcHeartbeat?.ToString()??"—");
    public static string PcAcknowledgement(PlcView? plc,bool online)=>!online||plc?.CanCommand!=true?"ПЛК видит ПК: —":
        "ПЛК видит ПК: "+(plc.Exchange?.PcHeartbeatHealthy switch{true=>"ДА",false=>"НЕТ",_=>"—"});
}
