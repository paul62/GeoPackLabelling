namespace PackLabelling.Contracts;

public static class PlcCpuText {
    public static PlcCpuMode CurrentMode(PlcView? plc,bool online,DateTimeOffset now) {
        if(!online||plc is null)return PlcCpuMode.Unknown;
        if(plc.Cpu is { ReadUtc:{} stamp } status && now>=stamp && now-stamp<=TimeSpan.FromSeconds(5) &&
            (status.Mode!=PlcCpuMode.Unknown||status.ResponseCode.HasValue))return status.Mode;
        return RunActive(plc,online)==true?PlcCpuMode.Run:PlcCpuMode.Unknown;
    }
    public static string Display(PlcView? plc,bool online,DateTimeOffset now)=>CurrentMode(plc,online,now) switch{
        PlcCpuMode.Run=>"ЦПУ: RUN",PlcCpuMode.Stop=>"ЦПУ: STOP",PlcCpuMode.Startup=>"ЦПУ: STARTUP",_=>"ЦПУ: неизвестно"};
    public static bool? ErrorActive(PlcView? plc,bool online)=>online&&plc?.CanCommand==true?plc.Exchange?.CpuErrorActive:null;
    public static bool? RunActive(PlcView? plc,bool online)=>online&&plc?.CanCommand==true?plc.Exchange?.CpuRunActive:null;
    public static string Diagnostics(PlcView? plc,bool online) {
        var status=plc?.Cpu;
        string led=RunActive(plc,online) switch{true=>"включён",false=>"выключен",_=>"нет данных"};
        return "Индикатор RUN: "+led+"\nКод S7.Net: "+(status?.ResponseCode is {} code?$"0x{code:X2}":"—")+
            "\nПрочитан: "+(status?.ReadUtc?.ToLocalTime().ToString("HH:mm:ss.fff")??"—")+
            (status?.Error is {} error?"\n"+error:"");
    }
}
