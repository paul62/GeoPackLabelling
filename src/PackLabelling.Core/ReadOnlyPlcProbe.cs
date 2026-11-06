using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record ReadOnlyPlcReport(string Id,bool RunConfirmed,PlcExecutionState Execution,uint Heartbeat,
    uint RunEpoch,int Samples,ApplicatorStep Cycle,ApplicatorFault FaultCode,bool Home,bool LabelPresent);

// No command queue, marker, printer or database. Only ConnectAsync and ReadAsync.
public static class ReadOnlyPlcProbe {
    public static async Task<ReadOnlyPlcReport> RunAsync(IPlcTransport transport,PlcOptions options,TimeSpan duration,
        CancellationToken ct,TimeProvider? clock=null,Action<ReadOnlyPlcReport>? progress=null,
        Func<int,CancellationToken,Task>? pause=null) {
        options.ValidateTiming();
        if(duration<TimeSpan.FromSeconds(1)||duration>TimeSpan.FromMinutes(5))throw new ArgumentOutOfRangeException(nameof(duration));
        clock??=TimeProvider.System;pause??=static(ms,token)=>Task.Delay(ms,token);
        var monitor=new PlcLivenessMonitor(options,clock);
        var second=PlcAreas.HasSecond(options)?new PlcLivenessMonitor(options,clock):null;PlcFrame? lastSecond=null;bool secondRunning=second is null;
        await DeadlineAsync(async token=>{await transport.ConnectAsync(token);return true;},options.ConnectTimeoutMs,transport,ct);
        long started=clock.GetTimestamp();int samples=0;
        ReadOnlyPlcReport? report=null;PlcFrame? last=null;
        while(clock.GetElapsedTime(started)<duration) {
            ct.ThrowIfCancellationRequested();
            last=await DeadlineAsync(token=>transport.ReadAsync(token),options.IoTimeoutMs,transport,ct);
            var state=monitor.Observe(last);samples++;
            if(second is not null){lastSecond=await DeadlineAsync(token=>transport.ReadAreaAsync(1,token),options.IoTimeoutMs,transport,ct);secondRunning=second.Observe(lastSecond).Execution==PlcExecutionState.Running;}
            report=new(options.Id,state.Execution==PlcExecutionState.Running&&secondRunning,state.Execution,last.Heartbeat,last.RunEpoch,
                samples,last.Cycle,last.FaultCode,last.HomePosition,last.LabelPresent);
            progress?.Invoke(report);
            await pause(options.PollMs,ct);
        }
        if(last is null||report is null)throw new IOException("Не получено ни одного кадра ПЛК.");
        // A RUN observed earlier cannot mask STOP, a restart or expiry at the end.
        var final=monitor.Observe(last);
        return report with{RunConfirmed=final.Execution==PlcExecutionState.Running&&(second is null||(lastSecond is not null&&second.Observe(lastSecond).Execution==PlcExecutionState.Running)),Execution=final.Execution};
    }
    private static async Task<T> DeadlineAsync<T>(Func<CancellationToken,Task<T>> operation,int timeout,
        IPlcTransport transport,CancellationToken ct) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        using var abort=deadline.Token.Register(transport.Abort);
        try {return await operation(deadline.Token).WaitAsync(deadline.Token);}
        catch(OperationCanceledException) {
            // WaitAsync's cancellation continuation can run before the registered
            // Abort callback. Do not let registration disposal suppress the abort.
            transport.Abort();throw;
        }
    }
}
