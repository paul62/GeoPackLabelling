using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ApplicatorJournalChecks {
    public static Task ObservationAndRetention() {
        var clock = new BatchPolicyChecks.Clock();
        var options = new EquipmentOptions {
            Plcs = [new() { Id = "roll", Role = PlcRole.RollApplicator }],
            Markers = [new() { Id = MarkerId.Roll, ApplicatorPlcId = "roll" }]
        };
        var state = new RuntimeState(options,clock);
        var frame = new PlcFrame(0,false,false,false,true,0,0,0,true,15,2,
            Cycle:ApplicatorStep.Fault,FaultCode:ApplicatorFault.ReturnTimeout);
        void Read(PlcFrame value) => state.Plc("roll",value,
            new(PlcExecutionState.Running,clock.GetTimestamp(),clock.GetUtcNow(),null));
        void Check(bool valid,string message) { if(!valid)throw new InvalidOperationException(message); }

        Read(frame);
        Read(frame);
        string? RollError()=>state.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Error;
        Check(state.Snapshot().ApplicatorAlarms!.Single() is { Known:true,Code:10 } &&
            state.ReadApplicatorJournal().Alarms.Single().Event=="Возникла" &&
            RollError()==ApplicatorAlarms.Text(ApplicatorFault.ReturnTimeout),"A repeated PLC frame duplicated or hid an alarm.");
        clock.Utc=clock.Utc.AddSeconds(4);
        Check(state.Snapshot().ApplicatorAlarms!.Single() is { Known:false,Code:null } &&
            state.ReadApplicatorJournal().Alarms is [{ Event:"Нет связи" }, { Event:"Возникла" }],
            "Watchdog expiry must log the loss and hide the stale alarm without clearing it.");
        Check(state.Snapshot().Journal.Count(e=>e.Message=="Ошибка связи")==1&&state.Snapshot().Plcs.Single().Error!.Contains("heartbeat"),
            "The operator journal must summarize the link fault once, with technical details available in diagnostics.");
        state.Plc("roll",null,error:"Connection closed");
        state.Plc("roll",frame,new(PlcExecutionState.AwaitingHeartbeat,0,default,null));
        Check(state.ReadApplicatorJournal().Alarms.Length==2,"A failed retry duplicated the loss or an unqualified frame restored the link.");
        Read(frame);
        Check(state.ReadApplicatorJournal().Alarms is [{ Event:"Связь восстановлена" }, { Event:"Нет связи" }, { Event:"Возникла" }],
            "A confirmed heartbeat must restore the link without duplicating the existing alarm.");

        var healthy = frame with { Fault=false,FaultCode=ApplicatorFault.None,Cycle=ApplicatorStep.Idle,RunEpoch=3 };
        Read(healthy);
        Check(RollError() is null,"A confirmed restart left a stale PLC alarm on the marker.");
        state.Marker(MarkerId.Roll,m=>m with{Error="Uncertain print result"});
        Read(healthy);
        Check(RollError()=="Uncertain print result","Clearing the PLC alarm also discarded an independent print error.");
        Read(healthy with { Cycle=ApplicatorStep.Printing });
        Read(healthy with { Cycle=ApplicatorStep.Printing });
        var journal=state.ReadApplicatorJournal();
        Check(state.Snapshot().ApplicatorAlarms!.Single() is { Known:true,Code:null } &&
            journal.Alarms.Length==4 && journal.Alarms[0].Event=="Снята","Only a valid clear can end the current alarm.");
        Check(journal.Work.Count(row=>row.Message=="Печать")==1,"Repeated polls duplicated the same cycle stage.");
        int operatorEntries=state.Snapshot().Journal.Length;
        state.LogApplicatorWork(MarkerId.Roll,"Рулон","Этикетка готова.","Подготовлено",showInMainJournal:false);
        state.ServiceOutputSent("roll","Vacuum",true);
        Check(state.Snapshot().Journal.Length==operatorEntries&&
            state.ReadApplicatorJournal().Work is [{ Event:"Команда отправлена" }, { Message:"Этикетка готова." }, ..],
            "Routine work must remain visible in the service journal without duplicating it in the operator journal.");
        for(int i=0;i<205;i++)state.LogApplicatorWork(MarkerId.Roll,"Рулон",i.ToString(),"Работа");
        journal=state.ReadApplicatorJournal();
        Check(journal.Work.Length==200 && journal.Work[0].Message=="204" && journal.Alarms.Length==4,
            "Work entries must be bounded and must not evict the alarm journal.");
        Check(new RuntimeState(options,clock).ReadApplicatorJournal() is { Alarms.Length:0,Work.Length:0 },
            "A new service instance retained old journal entries.");
        return Task.CompletedTask;
    }
}
