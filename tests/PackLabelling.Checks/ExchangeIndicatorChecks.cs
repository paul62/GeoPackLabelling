using System.Text.Json;
using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ExchangeIndicatorChecks {
    private static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
    public static async Task SuccessfulWritesAndLostReplies() {
        await using(var fixture=new Fixture()) {
            await fixture.Start();
            using var deadline=new CancellationTokenSource(3000);
            while(fixture.State.Snapshot().Plcs.Any(p=>p.Exchange?.PcStatusSentUtc is null))await Task.Delay(10,deadline.Token);
            Check(fixture.State.Snapshot().Plcs.All(p=>p.Exchange?.PcHeartbeat is >0),"Successful watchdog writes were not exposed for every applicator.");
        }
        var clock=new BatchPolicyChecks.Clock();var state=new RuntimeState(new(){Simulation=true,Plcs=[new(){Id="app",Role=PlcRole.RollApplicator}]},clock);
        var frame=new PlcFrame(10,true,true,false,false,1,2,3,true,4,7){PcHeartbeatHealthy=true};
        state.Plc("app",frame,new(PlcExecutionState.Running,clock.GetTimestamp(),clock.GetUtcNow(),null));
        var initial=state.Snapshot().Plcs.Single();Check(initial.Exchange?.PcHeartbeat is null,"A calculated PC heartbeat was displayed before a successful write.");
        state.PcStatusSent("app",new(55,7,false,true));var live=state.Snapshot().Plcs.Single();
        var round=JsonSerializer.Deserialize<PlcView>(JsonSerializer.Serialize(live,WireJson.Options),WireJson.Options)!;
        Check(round.Exchange is {PcHeartbeat:55,MarkingEnabled:false,AutomaticEnabled:true,PcHeartbeatHealthy:true}&&round.Exchange.Signals.Single(s=>s.Name=="Запрос").Active,"IPC lost directional exchange state or PLC watchdog acknowledgement.");
        state.PcStatusSent("app",new(99,8,true,false));Check(state.Snapshot().Plcs.Single().Exchange?.PcHeartbeat==55,"A write from another PLC epoch changed diagnostics.");
        clock.Utc=clock.Utc.AddSeconds(4);var stale=state.Snapshot().Plcs.Single();
        Check(stale.Execution==PlcExecutionState.HeartbeatLost&&stale.Exchange is null&&stale.LastSeen==initial.LastSeen,"Expired heartbeat retained current signal indicators or refreshed the last protocol answer.");
        Check(PlcExchangeText.ReplyAge(stale,clock.Utc).Contains("4,0",StringComparison.Ordinal)&&PlcExchangeText.Counters(stale,true)=="HEARTBEAT: —","Last reply age or unknown heartbeat display is misleading.");
        state.Plc("app",null,error:"Disconnected");Check(state.Snapshot().Plcs.Single().Exchange is null,"Disconnect retained current exchange bits.");
    }
}
