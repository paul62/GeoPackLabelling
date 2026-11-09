using PackLabelling.Contracts;
using PackLabelling.Core;

internal static class HeartbeatChecks {
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    private static PlcFrame Frame(uint heartbeat,uint epoch=1,bool running=true)=>new(0,false,true,false,false,0,12,11,running,heartbeat,epoch);
    private static PlcOptions Options(int timeout=3000)=>new(){Id="health",Role=PlcRole.RollLine,PollMs=50,IoTimeoutMs=200,HeartbeatTimeoutMs=timeout};
    private static async Task Fails(Task action) {
        try{await action;}catch(IOException){return;}
        throw new Exception("A blocked PLC operation succeeded.");
    }
    private static async Task Eventually(Func<bool> condition) {
        using var deadline=new CancellationTokenSource(3000);
        while(!condition())await Task.Delay(10,deadline.Token);
    }
    public static Task Startup() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);
        Check(monitor.Observe(Frame(1,0)).Execution==PlcExecutionState.Stopped,"Zero epoch accepted.");
        Check(monitor.Observe(Frame(1,running:false)).Execution==PlcExecutionState.Stopped,"Disabled program accepted.");
        Check(monitor.Observe(Frame(4)).Execution==PlcExecutionState.AwaitingHeartbeat,"First snapshot counted as executing.");
        clock.Advance(500);Check(monitor.Observe(Frame(5)).Execution==PlcExecutionState.AwaitingHeartbeat,"One change was enough.");
        clock.Advance(500);Check(monitor.Observe(Frame(6)).Execution==PlcExecutionState.Running,"Two changes were not accepted.");
        monitor.Reset();Check(monitor.Observe(Frame(7)).Execution==PlcExecutionState.AwaitingHeartbeat,"Reconnect reused qualification.");
        return Task.CompletedTask;
    }
    public static Task StaleGoodValues() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);
        monitor.Observe(Frame(1));clock.Advance(500);monitor.Observe(Frame(2));clock.Advance(500);monitor.Observe(Frame(3));
        for(int i=0;i<14;i++){clock.Advance(200);Check(monitor.Observe(Frame(3)).Execution==PlcExecutionState.Running,"Heartbeat expired early.");}
        clock.Advance(200);Check(monitor.Observe(Frame(3)).Execution==PlcExecutionState.HeartbeatLost,"Good reads refreshed a stopped counter.");
        return Task.CompletedTask;
    }
    public static Task RolloverAndClock() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);
        monitor.Observe(Frame(uint.MaxValue-1));clock.Advance(500);monitor.Observe(Frame(uint.MaxValue));
        clock.Advance(500);Check(monitor.Observe(Frame(0)).Execution==PlcExecutionState.Running,"UInt32 rollover rejected.");
        clock.JumpUtc(TimeSpan.FromDays(-100));clock.Advance(500);
        Check(monitor.Observe(Frame(1)).Execution==PlcExecutionState.Running,"Wall-clock adjustment changed watchdog timing.");
        Check(monitor.Observe(Frame(0)).Execution==PlcExecutionState.HeartbeatLost,"A backward counter was accepted.");
        return Task.CompletedTask;
    }
    public static Task LateResponse() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);
        monitor.Observe(Frame(1));clock.Advance(500);monitor.Observe(Frame(2));clock.Advance(500);monitor.Observe(Frame(3));
        clock.Advance(3000);Check(monitor.Observe(Frame(99)).Execution==PlcExecutionState.HeartbeatLost,"A late increment hid a gap.");
        clock.Advance(500);Check(monitor.Observe(Frame(100)).Execution==PlcExecutionState.AwaitingHeartbeat,"Recovered from one change.");
        clock.Advance(500);Check(monitor.Observe(Frame(101)).Execution==PlcExecutionState.Running,"Fresh recovery did not qualify.");
        return Task.CompletedTask;
    }
    public static Task Restart() {
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);
        var monitor=new PlcLivenessMonitor(options,clock);
        void Feed(uint hb,uint epoch=1){var f=Frame(hb,epoch);state.Plc(options.Id,f,monitor.Observe(f));}
        Feed(1);clock.Advance(500);Feed(2);clock.Advance(500);Feed(3);
        var permit=state.RequirePlc(options.Id);state.SetDatabase(true);state.SetRunning(true);
        Feed(1,2);
        Check(!state.Running&&state.Frame(options.Id) is null,"Restart kept automatic operation enabled.");
        clock.Advance(500);Feed(2,2);clock.Advance(500);Feed(3,2);
        Check(state.RequirePlc(options.Id).Frame.RunEpoch==2&&!state.Running,"Recovery resumed automatically.");
        bool rejected=false;try{state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch);}catch(IOException){rejected=true;}
        Check(rejected,"An old permit survived a restart.");state.SetDatabase(true);state.SetRunning(true);
        return Task.CompletedTask;
    }
    public static Task IndependentExpiry() {
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);
        var monitor=new PlcLivenessMonitor(options,clock);
        for(uint hb=1;hb<=3;hb++){var f=Frame(hb);state.Plc(options.Id,f,monitor.Observe(f));clock.Advance(500);}
        state.SetDatabase(true);state.SetRunning(true);clock.Advance(2500); // No read callback is delivered: network I/O is blocked.
        Check(state.Frame(options.Id) is null&&!state.Running,"Cached frame survived a blocked read.");
        var view=state.Snapshot().Plcs.Single();
        Check(view.Connected&&!view.CanCommand&&view.Execution==PlcExecutionState.HeartbeatLost,"Transport availability was confused with RUN.");
        return Task.CompletedTask;
    }
    public static async Task QueuedCommand() {
        var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]});var fake=new ControlledPlc();
        using var worker=new PlcWorker(options,()=>fake,state);await worker.StartAsync(default);
        try {
            await Eventually(()=>state.Frame(options.Id) is not null);
            fake.ReadGate=new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Eventually(()=>fake.Blocked);
            var write=worker.WriteAsync(new(PlcCommandCode.Apply,42),default);
            fake.Epoch=2;fake.ReadGate.TrySetResult();
            await Fails(write);await Eventually(()=>state.Frame(options.Id)?.RunEpoch==2);
            Check(fake.Writes.Count==0,"An old command was replayed after restart.");
            await worker.WriteAsync(new(PlcCommandCode.Reset,43),default);
            Check(fake.Writes.Single().ExpectedRunEpoch==2,"New command was not bound to the new epoch.");
        } finally{fake.ReadGate?.TrySetResult();await worker.StopAsync(default);}
    }
    public static Task SuspendedGuestClock() {
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);
        var monitor=new PlcLivenessMonitor(options,clock);
        for(uint hb=1;hb<=3;hb++){var f=Frame(hb);state.Plc(options.Id,f,monitor.Observe(f));clock.Advance(500);}
        state.SetDatabase(true);state.SetRunning(true);
        clock.JumpUtc(TimeSpan.FromSeconds(30)); // Guest's monotonic counter did not advance.
        Check(state.Frame(options.Id) is null&&!state.Running,"A VM pause preserved an old permit.");
        Check(monitor.Observe(Frame(60)).Execution==PlcExecutionState.HeartbeatLost,"Late response after suspension was trusted.");
        clock.Advance(500);Check(monitor.Observe(Frame(61)).Execution==PlcExecutionState.AwaitingHeartbeat,"VM resumed after only one change.");
        clock.Advance(500);Check(monitor.Observe(Frame(62)).Execution==PlcExecutionState.Running,"VM could not requalify.");
        return Task.CompletedTask;
    }
    public static async Task WorkerStopAndFreeze() {
        var options=Options(500);var state=new RuntimeState(new(){Simulation=true,Plcs=[options]});var fake=new ControlledPlc();
        using var worker=new PlcWorker(options,()=>fake,state);await worker.StartAsync(default);
        try {
            await Eventually(()=>state.Frame(options.Id) is not null);state.SetDatabase(true);state.SetRunning(true);
            fake.Running=false;
            await Eventually(()=>state.Snapshot().Plcs.Single().Execution==PlcExecutionState.Stopped);
            await Fails(worker.WriteAsync(new(PlcCommandCode.Reset,1),default));
            fake.Running=true;await Eventually(()=>state.Frame(options.Id) is not null);
            Check(!state.Running,"RUN recovery restarted reception.");
            fake.Freeze=true;
            await Eventually(()=>state.Snapshot().Plcs.Single().Execution==PlcExecutionState.HeartbeatLost);
            await Fails(worker.WriteAsync(new(PlcCommandCode.Reset,2),default));
            Check(fake.Writes.Count==0,"Stopped program received a command.");
        } finally{await worker.StopAsync(default);}
    }
    private sealed class Clock : TimeProvider {
        private long _ticks;
        private DateTimeOffset _utc=DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_ticks;
        public override DateTimeOffset GetUtcNow()=>_utc;
        public void Advance(int milliseconds){_ticks+=TimeSpan.FromMilliseconds(milliseconds).Ticks;_utc=_utc.AddMilliseconds(milliseconds);}
        public void JumpUtc(TimeSpan delta)=>_utc+=delta;
    }
    private sealed class ControlledPlc : IPlcTransport {
        public List<PcPlcStatus> PcStates=[];
        public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct){ct.ThrowIfCancellationRequested();lock(PcStates)PcStates.Add(status);return Task.CompletedTask;}
        public bool Running=true,Freeze,Blocked;
        public uint Epoch=1;
        private uint _heartbeat;
        public TaskCompletionSource? ReadGate;
        public List<PlcCommand> Writes=[];
        public Task ConnectAsync(CancellationToken ct)=>Task.CompletedTask;
        public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
            if(ReadGate is {Task.IsCompleted:false} gate){Blocked=true;await gate.Task.WaitAsync(ct);}
            if(!Freeze&&Running)_heartbeat=unchecked(_heartbeat+1);
            return Frame(_heartbeat,Epoch,Running);
        }
        public Task WriteAsync(PlcCommand command,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            if(!Running||command.ExpectedRunEpoch!=Epoch)throw new IOException("PLC rejected command.");
            Writes.Add(command);return Task.CompletedTask;
        }
        public void Abort(){}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}

