namespace PackLabelling.Contracts;

public static class PlcCpuText {
    public static PlcCpuMode CurrentMode(PlcView? plc,bool online,DateTimeOffset now)=>
        !online||plc?.Cpu?.ReadUtc is not {} stamp||now-stamp<TimeSpan.Zero||now-stamp>TimeSpan.FromSeconds(5)?PlcCpuMode.Unknown:plc.Cpu.Mode;
    public static string Display(PlcView? plc,bool online,DateTimeOffset now)=>CurrentMode(plc,online,now) switch{
        PlcCpuMode.Run=>"ЦПУ: RUN",PlcCpuMode.Stop=>"ЦПУ: STOP",_=>"ЦПУ: неизвестно"};
    public static string Diagnostics(PlcCpuStatus? status)=>
        "Фактический режим ЦПУ через S7 ReadStatus.\nКод S7.Net: "+(status?.ResponseCode is {} code?$"0x{code:X2}":"—")+
        "\nПрочитан: "+(status?.ReadUtc?.ToLocalTime().ToString("HH:mm:ss.fff")??"—")+
        (status?.Error is {} error?"\n"+error:"");
}
