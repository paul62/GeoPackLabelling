using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class ConnectionProbeChecks {
    private static PlcOptions Options()=>new(){Id="bench",PollMs=50,IoTimeoutMs=100,ConnectTimeoutMs=1000,HeartbeatTimeoutMs=1000};
    private static PlcFrame Frame(int sample,uint epoch=1,bool running=true)=>new(0,false,true,false,false,0,0,0,running,(uint)sample,epoch);
    private static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    public static async Task RunningWithoutWrites() {
        var clock=new Clock();await using var transport=new ReadTransport(clock,sample=>Frame(sample));
        var report=await ReadOnlyPlcProbe.RunAsync(transport,Options(),TimeSpan.FromSeconds(2),default,clock,pause:static(_,_)=>Task.CompletedTask);
        Check(report.RunConfirmed&&report.Samples>=3,"Two heartbeat changes did not qualify RUN.");
        Check(transport.Writes==0&&transport.Services==0,"Connection check wrote a command.");
    }
    public static async Task StoppedOrStaleCannotPass() {
        foreach(var(source,seconds) in new (Func<int,PlcFrame>,int)[] {
            (sample=>Frame(1),2),(sample=>Frame(sample,running:sample<4),2),
            (sample=>Frame(sample,epoch:sample<4?1u:2u),2),(sample=>Frame(Math.Min(sample,3)),4)}) {
            var clock=new Clock();await using var transport=new ReadTransport(clock,source);
            var report=await ReadOnlyPlcProbe.RunAsync(transport,Options(),TimeSpan.FromSeconds(seconds),default,clock,pause:static(_,_)=>Task.CompletedTask);
            Check(!report.RunConfirmed,"An earlier RUN masked stale/STOP/restart at the end.");
            Check(transport.Writes==0&&transport.Services==0,"A failed check wrote to the PLC.");
        }
    }
    public static async Task BlockedReadIsAborted() {
        var clock=new Clock();await using var transport=new ReadTransport(clock,sample=>Frame(sample)){Block=true};
        bool timedOut=false;
        try {await ReadOnlyPlcProbe.RunAsync(transport,Options(),TimeSpan.FromSeconds(2),default,clock,pause:static(_,_)=>Task.CompletedTask);}
        catch(OperationCanceledException){timedOut=true;}
        Check(timedOut&&transport.Aborts>0,"Blocked I/O did not revoke/abort the probe.");
        Check(transport.Writes==0,"A timeout sent a command.");
    }
    private sealed class Clock : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_ticks;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddTicks(_ticks);
        public void Advance()=>_ticks+=TimeSpan.FromMilliseconds(500).Ticks;
    }
    private sealed class ReadTransport(Clock clock,Func<int,PlcFrame> source) : IPlcTransport {
        public int Writes,Services,Aborts;private int _samples;
        public bool Block;
        public Task ConnectAsync(CancellationToken ct)=>Task.CompletedTask;
        public Task<PlcFrame> ReadAsync(CancellationToken ct) {
            if(Block)return new TaskCompletionSource<PlcFrame>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
            clock.Advance();return Task.FromResult(source(++_samples));
        }
        public Task WriteAsync(PlcCommand command,CancellationToken ct){Writes++;throw new Exception("Read-only probe attempted a write.");}
        public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct){Services++;throw new Exception("Read-only probe attempted a service output.");}
        public void Abort()=>Aborts++;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
