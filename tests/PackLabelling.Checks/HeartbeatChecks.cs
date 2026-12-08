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
    private static void Confirm(PlcLivenessMonitor monitor,Clock clock,uint value=2,uint epoch=1) {
        monitor.Observe(Frame(unchecked(value-1),epoch));monitor.Sent(value,epoch);clock.Advance(100);
        Check(monitor.Observe(Frame(value,epoch)).Execution==PlcExecutionState.Running,"A fresh challenge echo did not confirm the link.");
    }
    public static Task Startup() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);
        Check(monitor.Observe(Frame(1,0)).Execution==PlcExecutionState.Stopped,"Zero epoch accepted.");
        Check(monitor.Observe(Frame(1,running:false)).Execution==PlcExecutionState.Stopped,"Disabled FB accepted.");
        Check(monitor.Observe(Frame(4)).Execution==PlcExecutionState.AwaitingHeartbeat,"Readable values qualified the link.");
        monitor.Sent(5,1);clock.Advance(100);
        Check(monitor.Observe(Frame(6)).Execution==PlcExecutionState.AwaitingHeartbeat,"An unrelated changing counter qualified the link.");
        Check(monitor.Observe(Frame(5)).Execution==PlcExecutionState.Running,"Exact challenge echo was not accepted.");
        monitor.Reset();Check(monitor.Observe(Frame(5)).Execution==PlcExecutionState.AwaitingHeartbeat,"Reconnect reused an old echo.");
        return Task.CompletedTask;
    }
    public static Task StaleGoodValues() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);Confirm(monitor,clock);
        monitor.Sent(3,1);
        for(int i=0;i<14;i++){clock.Advance(200);Check(monitor.Observe(Frame(2)).Execution==PlcExecutionState.Running,"Echo expired early.");}
        clock.Advance(200);Check(monitor.Observe(Frame(2)).Execution==PlcExecutionState.HeartbeatLost,"Repeated good reads refreshed an old echo.");
        return Task.CompletedTask;
    }
    public static Task RolloverAndClock() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);Confirm(monitor,clock,uint.MaxValue);
        monitor.Sent(0,1);clock.Advance(100);Check(monitor.Observe(Frame(0)).Execution==PlcExecutionState.Running,"UInt32 echo rollover rejected.");
        clock.JumpUtc(TimeSpan.FromDays(-100));monitor.Sent(1,1);clock.Advance(100);
        Check(monitor.Observe(Frame(1)).Execution==PlcExecutionState.Running,"Backward wall clock changed the echo deadline.");
        return Task.CompletedTask;
    }
    public static Task LateResponse() {
        var clock=new Clock();var monitor=new PlcLivenessMonitor(Options(),clock);Confirm(monitor,clock);
        monitor.Sent(3,1);clock.Advance(3000);
        Check(monitor.Observe(Frame(3)).Execution==PlcExecutionState.HeartbeatLost,"A late correct echo hid the timeout.");
        Check(monitor.NextChallenge(2)!=3,"A timed-out challenge was reused for recovery.");
        monitor.Sent(4,1);clock.Advance(100);Check(monitor.Observe(Frame(3)).Execution==PlcExecutionState.AwaitingHeartbeat,"A stale reply qualified recovery.");
        Check(monitor.Observe(Frame(4)).Execution==PlcExecutionState.Running,"Fresh echo did not recover the link.");
        return Task.CompletedTask;
    }
    public static Task Restart() {
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);var monitor=new PlcLivenessMonitor(options,clock);
        void Feed(uint hb,uint epoch=1){var f=Frame(hb,epoch);state.Plc(options.Id,f,monitor.Observe(f));if(!monitor.WaitingForEcho)monitor.Sent(unchecked(hb+1),epoch);}
        Feed(1);clock.Advance(100);Feed(2);
        var permit=state.RequirePlc(options.Id);state.SetDatabase(true);state.SetRunning(true);
        using var active=state.TryBeginLine(UnitKind.Roll,MarkerId.Roll,automatic:true)??throw new Exception("The cycle did not start.");
        Feed(1,2);Check(!state.Running&&state.Frame(options.Id) is null,"Restart kept automatic operation enabled.");
        clock.Advance(100);Feed(2,2);
        Check(state.RequirePlc(options.Id).Frame.RunEpoch==2&&!state.Running,"Link recovery resumed marking automatically.");
        bool rejected=false;try{state.RequirePlc(options.Id,permit.Generation,permit.Frame.RunEpoch);}catch(IOException){rejected=true;}
        Check(rejected,"An old command permit survived restart.");return Task.CompletedTask;
    }
    public static Task IndependentExpiry() {
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);var monitor=new PlcLivenessMonitor(options,clock);
        monitor.Observe(Frame(1));monitor.Sent(2,1);clock.Advance(100);var f=Frame(2);state.Plc(options.Id,f,monitor.Observe(f));
        state.SetDatabase(true);state.SetRunning(true);clock.Advance(3000);
        Check(state.Frame(options.Id) is null&&!state.Running,"Blocked reads kept cached command permission.");
        Check(state.Snapshot().Plcs.Single().Execution==PlcExecutionState.HeartbeatLost,"Expired echo retained a running link.");return Task.CompletedTask;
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
        var clock=new Clock();var options=Options();var state=new RuntimeState(new(){Simulation=true,Plcs=[options]},clock);var monitor=new PlcLivenessMonitor(options,clock);
        Confirm(monitor,clock);var f=Frame(2);state.Plc(options.Id,f,monitor.Observe(f));state.SetDatabase(true);state.SetRunning(true);
        monitor.Sent(3,1);clock.JumpUtc(TimeSpan.FromSeconds(30));
        Check(state.Frame(options.Id) is null&&!state.Running,"A VM pause preserved the old permit.");
        Check(monitor.Observe(Frame(3)).Execution==PlcExecutionState.HeartbeatLost,"An echo after suspension hid the observation gap.");
        monitor.Sent(4,1);clock.Advance(100);Check(monitor.Observe(Frame(4)).Execution==PlcExecutionState.Running,"A new echo could not requalify.");return Task.CompletedTask;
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
            Check(state.Running,"An idle PLC did not return to Auto after reconnecting.");
            fake.Freeze=true;
            await Eventually(()=>state.Snapshot().Plcs.Single().Execution==PlcExecutionState.HeartbeatLost);
            await Fails(worker.WriteAsync(new(PlcCommandCode.Reset,2),default));
            Check(fake.Writes.Count==0,"Stopped program received a command.");
        } finally{await worker.StopAsync(default);}
    }
    public static async Task ApplicatorStartupReset() {
        var fault=Frame(0) with {Fault=true,FaultCode=ApplicatorFault.PcLinkUnstable,Cycle=ApplicatorStep.Fault,Ready=false};
        foreach(var (frame,role,expected) in new[]{
            (fault,PlcRole.RollApplicator,true),
            (fault with {LabelPresent=true},PlcRole.PalletSide1Applicator,false),
            (fault with {HomePosition=false},PlcRole.PalletSide2Applicator,false),
            (fault with {FaultCode=ApplicatorFault.PermissionLost},PlcRole.RollApplicator,false),
            (fault,PlcRole.RollLine,false)
        }) {
            var options=Options();options.Role=role;
            var state=new RuntimeState(new(){Simulation=true,Plcs=[options]});
            var plc=new ControlledPlc {ReportedFrame=frame};
            using var worker=new PlcWorker(options,()=>plc,state);
            await worker.StartAsync(default);
            try {
                await Eventually(()=>state.Frame(options.Id) is not null);
                if(expected)
                    Check(plc.Writes.Single() is {Code:PlcCommandCode.Reset,ExpectedRunEpoch:1},"Startup did not send one reset in the confirmed epoch.");
                else Check(plc.Writes.Count==0,"Startup reset actuated a non-applicator or cleared an unsafe fault.");
                plc.Epoch=2;
                await Eventually(()=>state.Frame(options.Id)?.RunEpoch==2);
                Check(plc.Writes.Count==(expected?1:0),"The startup reset was sent again on reconnection.");
            } finally {await worker.StopAsync(default);}
        }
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
        public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct){ct.ThrowIfCancellationRequested();lock(PcStates)PcStates.Add(status);if(!Freeze&&Running&&status.RunEpoch==Epoch)_heartbeat=status.Heartbeat;return Task.CompletedTask;}
        public bool Running=true,Freeze,Blocked;
        public uint Epoch=1;
        private uint _heartbeat;
        public TaskCompletionSource? ReadGate;
        public PlcFrame? ReportedFrame;
        public List<PlcCommand> Writes=[];
        public Task ConnectAsync(CancellationToken ct)=>Task.CompletedTask;
        public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
            if(ReadGate is {Task.IsCompleted:false} gate){Blocked=true;await gate.Task.WaitAsync(ct);}
            return ReportedFrame is {} frame?frame with {Heartbeat=_heartbeat,RunEpoch=Epoch,ProgramRunning=Running}:Frame(_heartbeat,Epoch,Running);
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

