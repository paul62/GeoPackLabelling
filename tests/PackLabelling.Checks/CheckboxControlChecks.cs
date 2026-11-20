using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class CheckboxControlChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static RuntimeState State() {
        var state=new RuntimeState(new(){Simulation=true,Plcs=[new(){Id="roll",Role=PlcRole.RollLine},new(){Id="pallet",Role=PlcRole.PalletLine}]});
        state.SetDatabase(true);Feed(state,"roll");Feed(state,"pallet");return state;
    }
    private static void Feed(RuntimeState state,string id,uint epoch=1)=>state.Plc(id,new(0,false,true,false,false,0,0,0,true,1,epoch),new(PlcExecutionState.Running,state.Clock.GetTimestamp(),state.Clock.GetUtcNow(),null));
    private static void Rearm(RuntimeState state,UnitKind kind){
        foreach(var marker in Enum.GetValues<MarkerId>().Where(m=>(m==MarkerId.Roll)==(kind==UnitKind.Roll)))state.ResetCycleHold(marker);
    }
    public static async Task IndependentAdmissionAndRecovery() {
        var state=State();var commands=new OperatorCommands(state,new SimulationRepository(),[]);
        Check(!state.Running,"Service startup resumed from saved enabled modes.");
        foreach(var kind in new[]{CommandKind.Start,CommandKind.Pause})Check(!(await commands.ExecuteAsync(new(Guid.NewGuid(),kind),default)).Accepted,"Legacy global command was still accepted.");
        foreach(bool enabled in new[]{false,true})Check((await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SetMarking,UnitKind:UnitKind.Roll,Enabled:enabled),default)).Accepted,"Checkbox command was rejected.");
        Check(!state.AutomaticEnabled(UnitKind.Roll),"Checkbox cleared a startup hold.");
        Rearm(state,UnitKind.Roll);
        Check(state.AutomaticEnabled(UnitKind.Roll)&&!state.AutomaticEnabled(UnitKind.Pallet),"Roll enabled an unrelated group.");
        Rearm(state,UnitKind.Pallet);state.Plc("roll",null);
        Check(!state.AutomaticEnabled(UnitKind.Roll)&&state.AutomaticEnabled(UnitKind.Pallet),"Roll disconnection stopped the healthy pallet group.");
        Feed(state,"roll",2);Check(state.AutomaticEnabled(UnitKind.Roll),"An idle link did not return to automatic admission.");
        using(state.TryBeginLine(UnitKind.Roll,MarkerId.Roll,automatic:true)??throw new Exception("The cycle did not start.")){
            state.Plc("roll",null);Feed(state,"roll",3);
        }
        Check(!state.AutomaticEnabled(UnitKind.Roll),"An interrupted cycle resumed without reconciliation.");
        state.SetMarking(UnitKind.Roll,true);Check(!state.AutomaticEnabled(UnitKind.Roll),"An unchanged checkbox bypassed cycle reconciliation.");
        Rearm(state,UnitKind.Roll);Check(state.AutomaticEnabled(UnitKind.Roll),"Checked recovery could not rearm.");
        state.SetDatabase(false);state.SetDatabase(true);
        Check(!state.Running,"SQL recovery resumed both groups without operator confirmation.");
        Rearm(state,UnitKind.Roll);Check(state.AutomaticEnabled(UnitKind.Roll)&&!state.AutomaticEnabled(UnitKind.Pallet),"SQL recovery rearmed the wrong group.");
        state.SetMarking(UnitKind.Roll,false);
        Check(state.TryBeginLine(UnitKind.Roll,automatic:true) is null,"Disabled group accepted an automatic reservation.");
        Check(state.TryReserveMarker(MarkerId.Roll,requiresMarking:false),"Disabled marking prevented an idle reset reservation.");
        state.Marker(MarkerId.Roll,v=>v with{Busy=false});
    }
    public static Task ConfigurationAndEnableFailure() {
        var state=State();state.SetMarking(UnitKind.Roll,false);state.SetMarking(UnitKind.Pallet,false);
        state.Plc("roll",null);
        bool denied=false;try{state.SetMarking(UnitKind.Roll,true);}catch(InvalidOperationException){denied=true;}
        Check(denied&&!state.MarkingEnabled(UnitKind.Roll),"Rejected rearm published an enabled mode.");
        using(state.BeginConfigurationChange()) {
            denied=false;try{state.SetMarking(UnitKind.Pallet,true);}catch(InvalidOperationException){denied=true;}
            Check(denied&&!state.Running,"A configuration lease allowed checkbox admission.");
        }
        Feed(state,"roll");state.SetMarking(UnitKind.Roll,true);Rearm(state,UnitKind.Roll);
        denied=false;try{using var change=state.BeginConfigurationChange();}catch(InvalidOperationException){denied=true;}
        Check(denied,"Settings changed while roll marking was enabled.");
        var station=new RuntimeState(new(){Simulation=true,Plcs=[
            new(){Id="winder",Role=PlcRole.RollLine},new(){Id="roll-app",Role=PlcRole.RollApplicator}
        ]});
        station.SetDatabase(true);station.SetMarking(UnitKind.Roll,false);
        Feed(station,"winder");
        station.Plc("roll-app",new(0,false,true,false,false,0,0,0,true,2,1),
            new(PlcExecutionState.AwaitingHeartbeat,station.Clock.GetTimestamp(),station.Clock.GetUtcNow(),"ФБ вернул PcHeartbeatHealthy=FALSE."));
        string? blocker=null;
        try{station.SetMarking(UnitKind.Roll,true);}catch(InvalidOperationException failure){blocker=failure.Message;}
        Check(!station.MarkingEnabled(UnitKind.Roll)&&blocker?.Contains("roll-app")==true&&
              blocker.Contains("нет связи")&&!blocker.Contains("winder")&&
              station.Snapshot().Plcs.Single(p=>p.Id=="roll-app").Error?.Contains("PcHeartbeatHealthy=FALSE")==true,
            "A readable but unqualified applicator was not identified as the checkbox blocker.");
        station.Plc("roll-app",new(0,false,true,false,false,0,0,0,true,3,1){ServiceModeActive=true},
            new(PlcExecutionState.Running,station.Clock.GetTimestamp(),station.Clock.GetUtcNow(),null));
        station.SetMarking(UnitKind.Roll,true);
        Check(station.PcStatus(PlcRole.RollApplicator,3,1).MarkingEnabled,"A service frame prevented switching to auto.");
        Feed(station,"roll-app");Rearm(station,UnitKind.Roll);
        Check(station.AutomaticEnabled(UnitKind.Roll),"Qualifying the named applicator did not allow rearming.");
        return Task.CompletedTask;
    }
    public static async Task DisableAfterAdmittedCycle() {
        MarkingMode? saved=null;
        await using var f=new Fixture(includeLines:true,saveMarking:mode=>saved=mode);
        await f.Start();f.State.SetDatabase(true);f.State.SetMarking(UnitKind.Pallet,false);f.State.SetRunning(true);
        var line=f.LinePlcs[UnitKind.Roll];
        using var timeout=new CancellationTokenSource(6000);
        async Task Wait(Func<bool> condition) {while(!condition())await Task.Delay(20,timeout.Token);}
        await Wait(()=>line.Preparations==1);
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
        var reply=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.SetMarking,Marker:MarkerId.Roll,UnitKind:UnitKind.Roll,Enabled:false),default);
        Check(reply.Accepted&&reply.Snapshot.Marking is {RollEnabled:true,RollDisablePending:true}&&saved?.RollEnabled==false,
            "The operator needs another click, or an in-flight job lost its marking permission.");
        Check(f.State.PcStatus(PlcRole.RollApplicator,1,1).MarkingEnabled,"The applicator switched modes in the middle of a prepared job.");
        line.ApplyRequest=true;
        await Wait(()=>line.Completions==1&&f.State.Snapshot().Marking?.RollEnabled==false);
        line.ApplyRequest=false;line.OfferedSequence++;line.UnitNumber++;line.Request=true;
        await Wait(()=>line.Completions==2);
        Check(f.Printers[MarkerId.Roll].Calls==1&&f.Plcs[MarkerId.Roll].Applications==1&&
            f.State.Snapshot().Marking?.RollDisablePending==false,"The queued disable changed the active job or printed the next job.");
    }
    public static async Task ResetWithMarkingDisabled() {
        await using var f=new Fixture();await f.Start();
        f.State.SetMarking(UnitKind.Roll,false);
        f.State.SetDatabase(false);
        var commands=new OperatorCommands(f.State,f.Repository,f.Markers.Values);
        var reset=await commands.ExecuteAsync(new(Guid.NewGuid(),CommandKind.Reset,MarkerId.Roll),default);
        Check(reset.Accepted,"Disabled marking rejected an idle reset command: "+reset.Message);
        using var timeout=new CancellationTokenSource(3000);
        while(f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Busy)await Task.Delay(10,timeout.Token);
        Check(!f.State.MarkingEnabled(UnitKind.Roll)&&f.State.Snapshot().Markers.Single(m=>m.Id==MarkerId.Roll).Error is null&&f.Printers.Values.All(p=>p.Calls==0),"Reset enabled marking, printed or failed while disabled.");
    }

}
