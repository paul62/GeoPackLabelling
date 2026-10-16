using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record PlcLiveness(PlcExecutionState Execution,long LastHeartbeatTimestamp,string? Error);

// A UA session and Good quality do not prove that the PLC application is executing.
// Two forward counter changes are required after every disconnect, timeout or new epoch.
public sealed class PlcLivenessMonitor(PlcOptions options,TimeProvider clock) {
    private bool _initialized;
    private uint _heartbeat,_epoch;
    private long _changedAt;
    private int _changes;
    public void Reset(){_initialized=false;_changes=0;}
    public PlcLiveness Observe(PlcFrame frame) {
        long now=clock.GetTimestamp();
        if(!frame.ProgramRunning || frame.RunEpoch==0) {
            Reset();
            return new(PlcExecutionState.Stopped,now,frame.RunEpoch==0?"Не подтверждён номер запуска ПЛК.":"Программа ПЛК не разрешена.");
        }
        if(!_initialized || frame.RunEpoch!=_epoch) {
            _initialized=true;_epoch=frame.RunEpoch;_heartbeat=frame.Heartbeat;_changedAt=now;_changes=0;
            return Waiting();
        }
        // A late response cannot make a gap in observation disappear, even if its counter advanced.
        bool expired=clock.GetElapsedTime(_changedAt,now)>=TimeSpan.FromMilliseconds(options.HeartbeatTimeoutMs);
        uint delta=unchecked(frame.Heartbeat-_heartbeat);
        if(expired) {
            _changes=0;
            if(delta!=0){_heartbeat=frame.Heartbeat;_changedAt=now;}
            return new(PlcExecutionState.HeartbeatLost,_changedAt,"Heartbeat ПЛК не подтверждён вовремя.");
        }
        if(delta>uint.MaxValue/2) {
            Reset();
            return new(PlcExecutionState.HeartbeatLost,now,"Счётчик heartbeat ПЛК пошёл назад.");
        }
        if(delta!=0){_heartbeat=frame.Heartbeat;_changedAt=now;_changes=Math.Min(2,_changes+1);}
        return _changes>=2?new(PlcExecutionState.Running,_changedAt,null):Waiting();
    }
    private PlcLiveness Waiting()=>new(PlcExecutionState.AwaitingHeartbeat,_changedAt,"Ожидание двух изменений heartbeat ПЛК.");
}
