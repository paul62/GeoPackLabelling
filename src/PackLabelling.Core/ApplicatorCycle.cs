using PackLabelling.Contracts;

namespace PackLabelling.Core;

public enum ApplicatorStep : byte { Idle=0, AirAssist=5, Printing=10, BlowAfterSensor=12, VacuumOverlap=15, AwaitingApply=20, Forward=30, Returning=40, Fault=250 }
public enum ApplicatorFault : ushort {
    None=0, LabelBeforePrint=1, PadBeforePrint=2, NotHome=3, LowerLimit=4,
    PrintTimeout=5, NoLabelAfterPrint=6, LabelLost=7, ForwardTimeout=8,
    LabelNotReleased=9, ReturnTimeout=10, PermissionLost=11, RestartRequired=12,
    PrintFinishedStuck=13, SensorConflict=14, InvalidParameters=15, PcHeartbeatLost=16,
    PrinterNotReady=17, ApplyRequestTimeout=18, ApplyPermissionLost=19, ConflictingServiceCommands=20,
    ServiceTimeout=21, ServiceDuringCycle=22, EpochExhausted=23, NoMarkingObject=24, PcLinkUnstable=25
}
public sealed class ApplicatorParameters {
    public int BlowLeadMs {get;set;}=100;
    public int PrintTimeoutMs {get;set;}=15000;
    public int ForwardTimeoutMs {get;set;}=5000;
    public int ReturnTimeoutMs {get;set;}=5000;
    public int LabelReleaseDelayMs {get;set;}=300;
    public void Validate() {
        if(BlowLeadMs is <20 or >3000 || PrintTimeoutMs is <100 or >120000 ||
            ForwardTimeoutMs is <100 or >60000 || ReturnTimeoutMs is <100 or >60000 ||
            LabelReleaseDelayMs is <20 or >10000 || LabelReleaseDelayMs>=ReturnTimeoutMs)
            throw new ArgumentException("Некорректные таймеры цикла аппликатора.");
    }
}
public sealed record ApplicatorInputs(bool Home=true,bool Label=false,bool PadContact=false,bool LowerLimit=false,
    bool Enable=true);

// Executable reference model for simulation/tests. Physical outputs are controlled by the PLC FB.
public sealed class ApplicatorCycle(ApplicatorParameters parameters) {
    private long _age;
    private uint _blowAfterSensorMs;
    private bool _leftHome,_resetHold;
    private ApplicatorFault _returnFault;
    public ApplicatorStep Step {get;private set;}=ApplicatorStep.Idle;
    public ApplicatorFault Fault {get;private set;}
    public uint ActiveJob {get;private set;}
    public uint PrintedSequence {get;private set;}
    public uint AppliedSequence {get;private set;}
    public uint PrintPermitSequence {get;private set;}
    public bool Blow=>Step is ApplicatorStep.AirAssist or ApplicatorStep.Printing or ApplicatorStep.BlowAfterSensor or ApplicatorStep.VacuumOverlap;
    public bool Vacuum=>Step is ApplicatorStep.VacuumOverlap or ApplicatorStep.AwaitingApply or ApplicatorStep.Forward;
    public bool ForwardValve=>Step==ApplicatorStep.Forward;
    public bool BackValve(ApplicatorInputs input)=>input.Enable&&!ForwardValve;
    public bool Ready=>Step!=ApplicatorStep.Fault;
    public bool LabelReady=>Step==ApplicatorStep.AwaitingApply;
    public bool SuccessPulse {get;private set;}
    private void Go(ApplicatorStep step){Step=step;_age=0;}
    private void Alarm(ApplicatorFault fault){if(Step==ApplicatorStep.Fault&&Fault!=ApplicatorFault.None)return;_resetHold=false;_returnFault=ApplicatorFault.None;Fault=fault;Go(ApplicatorStep.Fault);}
    public void Scan(ApplicatorInputs input,int elapsedMs,PlcCommand? command=null,bool firstScan=false) {
        if(elapsedMs<0)throw new ArgumentOutOfRangeException(nameof(elapsedMs));
        SuccessPulse=false;_age=Math.Min(int.MaxValue,_age+(long)elapsedMs);
        if(firstScan||(command?.Code==PlcCommandCode.Reset&&Step is (ApplicatorStep.Fault or ApplicatorStep.AwaitingApply or ApplicatorStep.Idle))) {
            Fault=ApplicatorFault.None;PrintPermitSequence=0;_leftHome=false;
            _resetHold=true;_returnFault=ApplicatorFault.None;Go(ApplicatorStep.Idle);return;
        }
        try{parameters.Validate();}catch(ArgumentException){if(!_resetHold)Alarm(ApplicatorFault.InvalidParameters);return;}
        if(_resetHold) {
            if(input.Enable&&input.Home&&!input.Label&&!input.PadContact&&!input.LowerLimit)_resetHold=false;
            else if(command?.Code!=PlcCommandCode.AnnouncePrint||!input.Enable)return;
        }
        if(!input.Enable){Alarm(ApplicatorFault.PermissionLost);return;}
        if(command?.Code==PlcCommandCode.AnnouncePrint&&Step==ApplicatorStep.Idle&&command.JobSequence>ActiveJob) {
            if(input.Label){Alarm(ApplicatorFault.LabelBeforePrint);return;}
            if(input.PadContact){Alarm(ApplicatorFault.PadBeforePrint);return;}
            if(!input.Home){Alarm(ApplicatorFault.NotHome);return;}
            if(input.LowerLimit){Alarm(ApplicatorFault.LowerLimit);return;}
            ActiveJob=command.JobSequence;PrintPermitSequence=0;_blowAfterSensorMs=command.RequestSequence<=10000?command.RequestSequence:0;_leftHome=false;Go(ApplicatorStep.AirAssist);
            return;
        }
        switch(Step) {
            case ApplicatorStep.AirAssist:
                if(input.Label)Alarm(ApplicatorFault.LabelBeforePrint);
                else if(input.PadContact)Alarm(ApplicatorFault.PadBeforePrint);
                else if(!input.Home)Alarm(ApplicatorFault.NotHome);
                else if(input.LowerLimit)Alarm(ApplicatorFault.LowerLimit);
                else if(_age>=parameters.BlowLeadMs){PrintPermitSequence=ActiveJob;Go(ApplicatorStep.Printing);}
                break;
            case ApplicatorStep.Printing:
                if(input.PadContact){Alarm(ApplicatorFault.PadBeforePrint);break;}
                if(!input.Home){Alarm(ApplicatorFault.NotHome);break;}
                if(input.LowerLimit){Alarm(ApplicatorFault.LowerLimit);break;}
                if(_blowAfterSensorMs>0) {
                    if(_age>=_blowAfterSensorMs) {
                        if(input.Label)Go(ApplicatorStep.VacuumOverlap);
                        else Alarm(ApplicatorFault.NoLabelAfterPrint);
                    }
                } else if(_age>=parameters.PrintTimeoutMs)Alarm(ApplicatorFault.NoLabelAfterPrint);
                else if(input.Label)Go(ApplicatorStep.VacuumOverlap);
                break;
            case ApplicatorStep.VacuumOverlap:
                if(!input.Label)Alarm(ApplicatorFault.LabelLost);
                else if(!input.Home||input.PadContact||input.LowerLimit)Alarm(ApplicatorFault.SensorConflict);
                else if(_age>=100){PrintedSequence=ActiveJob;Go(ApplicatorStep.AwaitingApply);}
                break;
            case ApplicatorStep.AwaitingApply:
                if(!input.Label){Alarm(ApplicatorFault.LabelLost);break;}
                if(input.PadContact){Alarm(ApplicatorFault.PadBeforePrint);break;}
                if(!input.Home){Alarm(ApplicatorFault.NotHome);break;}
                if(input.LowerLimit){Alarm(ApplicatorFault.LowerLimit);break;}
                if(command?.Code==PlcCommandCode.Apply&&command.JobSequence==ActiveJob)Go(ApplicatorStep.Forward);
                break;
            case ApplicatorStep.Forward:
                if(!input.Home)_leftHome=true;
                if((input.PadContact||input.LowerLimit)&&(input.Home||!_leftHome))Alarm(ApplicatorFault.SensorConflict);
                else if(input.LowerLimit&&!input.PadContact)Alarm(ApplicatorFault.NoMarkingObject);
                else if(!input.Label&&input.Home)Alarm(ApplicatorFault.LabelLost);
                else if(input.PadContact||!input.Label) {
                    if(!input.Label)_returnFault=ApplicatorFault.LabelLost;
                    Go(ApplicatorStep.Returning);
                }
                else if(_age>=parameters.ForwardTimeoutMs)Alarm(ApplicatorFault.ForwardTimeout);
                break;
            case ApplicatorStep.Returning:
                if(input.Home&&(input.PadContact||input.LowerLimit))Alarm(ApplicatorFault.SensorConflict);
                else if(input.Home&&_returnFault!=ApplicatorFault.None)Alarm(_returnFault);
                else if(_returnFault==ApplicatorFault.None&&_age>=parameters.LabelReleaseDelayMs&&input.Label)Alarm(ApplicatorFault.LabelNotReleased);
                else if(_returnFault==ApplicatorFault.None&&input.Home&&!input.Label&&_age>=parameters.LabelReleaseDelayMs) {
                    AppliedSequence=ActiveJob;SuccessPulse=true;Go(ApplicatorStep.Idle);
                } else if(_age>=parameters.ReturnTimeoutMs)Alarm(ApplicatorFault.ReturnTimeout);
                break;
        }
    }
}
public static class ApplicatorAlarms {
    public static string Text(ApplicatorFault fault)=>fault switch {
        ApplicatorFault.LabelBeforePrint=>"Этикетка на подушке перед печатью",
        ApplicatorFault.PadBeforePrint=>"Датчик подушки сработал до нанесения",
        ApplicatorFault.NotHome=>"Аппликатор не в начальном положении",
        ApplicatorFault.LowerLimit=>"Нижнее положение при движении вперёд",
        ApplicatorFault.PrintTimeout=>"Нет подтверждения окончания печати",
        ApplicatorFault.NoLabelAfterPrint=>"Нет этикетки за время печати",
        ApplicatorFault.LabelLost=>"Потеря этикетки до контакта с изделием",
        ApplicatorFault.ForwardTimeout=>"Тайм-аут движения вперёд",
        ApplicatorFault.LabelNotReleased=>"Этикетка не снята с подушки",
        ApplicatorFault.ReturnTimeout=>"Тайм-аут возврата в начальное положение",
        ApplicatorFault.PermissionLost=>"Нет разрешения машины",
        ApplicatorFault.RestartRequired=>"Проверить состояние после запуска ПЛК",
        ApplicatorFault.PrintFinishedStuck=>"Сигнал окончания печати не сброшен",
        ApplicatorFault.SensorConflict=>"Противоречие датчиков начального положения и подушки",
        ApplicatorFault.InvalidParameters=>"Некорректные параметры цикла",
        ApplicatorFault.PcHeartbeatLost=>"Нет связи с ПК маркировки",
        ApplicatorFault.PrinterNotReady=>"Принтер не готов",
        ApplicatorFault.ApplyRequestTimeout=>"Истекло время ожидания запроса нанесения",
        ApplicatorFault.ApplyPermissionLost=>"Потеряно разрешение на нанесение",
        ApplicatorFault.ConflictingServiceCommands=>"Конфликт сервисных команд",
        ApplicatorFault.ServiceTimeout=>"Истекло допустимое время включения сервисного выхода",
        ApplicatorFault.ServiceDuringCycle=>"Сервисный режим включён во время цикла",
        ApplicatorFault.EpochExhausted=>"Исчерпан счётчик запусков блока обмена",
        ApplicatorFault.NoMarkingObject=>"Нет объекта маркировки",
        ApplicatorFault.PcLinkUnstable=>"Нестабильная связь",
        _=>"Авария аппликатора: "+(ushort)fault
    };
}
public sealed class PlcFaultException(string id,ApplicatorFault fault):IOException($"ПЛК {id}: {ApplicatorAlarms.Text(fault)}") {
    public ApplicatorFault FaultCode {get;}=fault;
}
