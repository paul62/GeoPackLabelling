using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
namespace PackLabelling.Service;
// The guard owns ExecuteTask monitoring; expected device errors stay inside their individual workers.
internal sealed class GuardedHostedService(BackgroundService worker,ILogger<GuardedHostedService> logger,ServiceDiagnostics diagnostics) : IHostedService,IDisposable {
    private int _stopping;
    private Task? _monitor;
    public async Task StartAsync(CancellationToken ct) {
        try { await worker.StartAsync(ct);_monitor=MonitorAsync(); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex){Fatal(ex);}
    }
    private async Task MonitorAsync() {
        try {
            if(worker.ExecuteTask is not null)await worker.ExecuteTask;
            if(Volatile.Read(ref _stopping)==0)Fatal(new InvalidOperationException("Background worker stopped unexpectedly."));
        } catch(OperationCanceledException) when(Volatile.Read(ref _stopping)!=0){ }
        catch(Exception ex){if(Volatile.Read(ref _stopping)==0)Fatal(ex);}
    }
    private void Fatal(Exception ex) {
        diagnostics.Failure("Background worker failed: "+worker.GetType().Name,ex);
        try { logger.LogCritical(ex,"Worker {Worker} failed; Windows Service recovery will restart the process.",worker.GetType().Name); }
        catch(Exception loggingError){diagnostics.Write("ERROR","Windows/host logging also failed.",loggingError);}
        Environment.Exit(1);
    }
    public async Task StopAsync(CancellationToken ct) {
        Interlocked.Exchange(ref _stopping,1);
        await worker.StopAsync(ct);
        if(_monitor is not null)await _monitor.WaitAsync(ct);
    }
    public void Dispose()=>worker.Dispose();
}
