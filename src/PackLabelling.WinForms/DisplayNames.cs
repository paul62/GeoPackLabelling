using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal static class DisplayNames {
    public static string Execution(PlcExecutionState state)=>DeviceAvailabilityText.Execution(state);
    public static string Marker(MarkerId id)=>id switch{MarkerId.Roll=>"Рулон",MarkerId.PalletSide1=>"Поддон · сторона 1",_=>"Поддон · сторона 2"};
    public static string Role(PlcRole role)=>DeviceAvailabilityText.Role(role);
    public static string Stage(JobStage stage)=>stage switch{JobStage.Queued=>"В очереди",JobStage.Sending=>"Передача",JobStage.Sent=>"Данные переданы",JobStage.Printed=>"Напечатано",JobStage.Applied=>"Нанесено",JobStage.Failed=>"Ошибка",_=>"Проверить результат"};
}
