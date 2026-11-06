using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record PlcLiveness(PlcExecutionState Execution,long LastHeartbeatTimestamp,DateTimeOffset LastHeartbeatUtc,string? Error);

// A connection and readable values do not prove that the PLC application is executing.
// Two forward counter changes are required after every disconnect, timeout or new epoch.
public sealed class PlcLivenessMonitor(PlcOptions options,TimeProvider clock) {
    private bool _initialized;
    private uint _heartbeat,_epoch;
    private long _changedAt;
    private DateTimeOffset _changedUtc;
    private int _changes;
    public void Reset(){_initialized=false;_changes=0;}
    public PlcLiveness Observe(PlcFrame frame) {
        long now=clock.GetTimestamp();
        var utc=clock.GetUtcNow();
        if(!frame.ProgramRunning || frame.RunEpoch==0) {
            Reset();
            return new(PlcExecutionState.Stopped,now,utc,frame.RunEpoch==0?"Не подтверждён номер запуска ПЛК.":"Программа ПЛК не разрешена.");
        }
        if(!_initialized || frame.RunEpoch!=_epoch) {
            _initialized=true;_epoch=frame.RunEpoch;_heartbeat=frame.Heartbeat;_changedAt=now;_changedUtc=utc;_changes=0;
            return Waiting();
        }
        // A late response cannot make a gap in observation disappear, even if its counter advanced.
        var timeout=TimeSpan.FromMilliseconds(options.HeartbeatTimeoutMs);
        // Some virtual clocks pause with a suspended VM. A forward UTC gap can only revoke,
        // never extend, a permit. Backward wall-clock changes still use the monotonic deadline.
        bool expired=clock.GetElapsedTime(_changedAt,now)>=timeout||utc-_changedUtc>=timeout;
        uint delta=unchecked(frame.Heartbeat-_heartbeat);
        if(expired) {
            _changes=0;
            if(delta!=0){_heartbeat=frame.Heartbeat;_changedAt=now;_changedUtc=utc;}
            return new(PlcExecutionState.HeartbeatLost,_changedAt,_changedUtc,"Heartbeat ПЛК не подтверждён вовремя.");
        }
        if(delta>uint.MaxValue/2) {
            Reset();
            return new(PlcExecutionState.HeartbeatLost,now,utc,"Счётчик heartbeat ПЛК пошёл назад.");
        }
        if(delta!=0){_heartbeat=frame.Heartbeat;_changedAt=now;_changedUtc=utc;_changes=Math.Min(2,_changes+1);}
        return _changes>=2?new(PlcExecutionState.Running,_changedAt,_changedUtc,null):Waiting();
    }
    private PlcLiveness Waiting()=>new(PlcExecutionState.AwaitingHeartbeat,_changedAt,_changedUtc,"Ожидание двух изменений heartbeat ПЛК.");
}
