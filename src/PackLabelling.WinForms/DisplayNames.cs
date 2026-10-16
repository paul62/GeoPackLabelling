using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal static class DisplayNames {
    public static string Execution(PlcExecutionState state)=>state switch {
        PlcExecutionState.Running=>"RUN подтверждён",PlcExecutionState.Stopped=>"Нет RUN",
        PlcExecutionState.HeartbeatLost=>"Нет heartbeat",PlcExecutionState.AwaitingHeartbeat=>"Проверка RUN",_=>"Нет связи"
    };
    public static string Marker(MarkerId id)=>id switch{MarkerId.Roll=>"Рулон",MarkerId.PalletSide1=>"Поддон · сторона 1",_=>"Поддон · сторона 2"};
    public static string Role(PlcRole role)=>role switch{PlcRole.RollLine=>"Линия рулонов",PlcRole.PalletLine=>"Линия поддонов",PlcRole.RollApplicator=>"Аппликатор рулона",PlcRole.PalletSide1Applicator=>"Аппликатор · сторона 1",_=>"Аппликатор · сторона 2"};
    public static string Stage(JobStage stage)=>stage switch{JobStage.Queued=>"В очереди",JobStage.Sending=>"Передача",JobStage.Sent=>"Данные переданы",JobStage.Printed=>"Напечатано",JobStage.Applied=>"Нанесено",JobStage.Failed=>"Ошибка",_=>"Проверить результат"};
}
