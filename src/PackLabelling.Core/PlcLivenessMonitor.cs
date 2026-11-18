using PackLabelling.Contracts;
using System.Security.Cryptography;

namespace PackLabelling.Core;

public sealed record PlcLiveness(PlcExecutionState Execution,long LastHeartbeatTimestamp,DateTimeOffset LastHeartbeatUtc,string? Error);

// Only a reply to our outstanding challenge proves the complete PC -> FB -> PC path.
public sealed class PlcLivenessMonitor(PlcOptions options,TimeProvider clock) {
    private uint _epoch;
    private uint _sequence=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
    private uint? _pending;
    private bool _confirmed;
    private long _sentAt,_ackAt;
    private DateTimeOffset _sentUtc,_ackUtc;
    public bool WaitingForEcho=>_pending.HasValue;
    public uint NextChallenge(uint echo) {
        _sequence=unchecked(_sequence+1);
        if(_sequence==echo)_sequence=unchecked(_sequence+1);
        return _sequence;
    }
    public void Reset(){_epoch=0;_pending=null;_confirmed=false;}
    public void Sent(uint value,uint epoch) {
        if(epoch==0||epoch!=_epoch)throw new IOException("Не подтверждена эпоха ПЛК перед записью счётчика.");
        if(_pending.HasValue)throw new InvalidOperationException("Предыдущий счётчик ещё не подтверждён ПЛК.");
        _sequence=value;_pending=value;_sentAt=clock.GetTimestamp();_sentUtc=clock.GetUtcNow();
    }
    public PlcLiveness Observe(PlcFrame frame) {
        long now=clock.GetTimestamp();var utc=clock.GetUtcNow();
        if(!frame.ProgramRunning||frame.RunEpoch==0) {
            Reset();return new(PlcExecutionState.Stopped,now,utc,$"Выполнение блока обмена не подтверждено: ProgramRunning={frame.ProgramRunning}, RunEpoch={frame.RunEpoch}. Проверьте безусловный вызов FB и FirstScan.");
        }
        if(_epoch!=frame.RunEpoch) {
            Reset();_epoch=frame.RunEpoch;_ackAt=now;_ackUtc=utc;
            return Waiting();
        }
        var timeout=TimeSpan.FromMilliseconds(options.HeartbeatTimeoutMs);
        bool Expired(long stamp,DateTimeOffset date)=>clock.GetElapsedTime(stamp,now)>=timeout||utc-date>=timeout;
        if((_confirmed&&Expired(_ackAt,_ackUtc))||(_pending.HasValue&&Expired(_sentAt,_sentUtc))) {
            string expected=_pending?.ToString()??"—";
            _pending=null;_confirmed=false;
            return new(PlcExecutionState.HeartbeatLost,_ackAt,_ackUtc,
                $"Тайм-аут эхо {_epoch}: Tx={expected}, Rx={frame.Heartbeat}, PcHeartbeatHealthy={frame.PcHeartbeatHealthy}, лимит {options.HeartbeatTimeoutMs} мс.");
        }
        if(_pending.HasValue&&frame.Heartbeat==_pending.Value) {
            _pending=null;_confirmed=frame.PcHeartbeatHealthy!=false;_ackAt=now;_ackUtc=utc;
            if(!_confirmed)
                return new(PlcExecutionState.AwaitingHeartbeat,_ackAt,_ackUtc,
                    $"ПЛК вернул счётчик {frame.Heartbeat}, PcHeartbeatHealthy=FALSE. Ожидается подтверждение watchdog на стороне ПЛК.");
        }
        return _confirmed?new(PlcExecutionState.Running,_ackAt,_ackUtc,null):Waiting();
    }
    private PlcLiveness Waiting()=>new(PlcExecutionState.AwaitingHeartbeat,_ackAt,_ackUtc,"Ожидание эхо счётчика ПК от блока ПЛК.");
}
