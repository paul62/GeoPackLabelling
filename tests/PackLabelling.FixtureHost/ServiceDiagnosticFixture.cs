using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PackLabelling.Service;

internal static class ServiceDiagnosticFixture {
    internal static async Task RunAsync(string directory) {
        using var diagnostic=ServiceDiagnostics.Open([directory]);diagnostic.AttachProcessEvents();diagnostic.Stage("worker-failure-fixture");
        using var guard=new GuardedHostedService(new DiagnosticFaultWorker(),new ThrowingLogger(),diagnostic);
        await guard.StartAsync(CancellationToken.None);await Task.Delay(TimeSpan.FromSeconds(10));
        throw new Exception("The guard did not terminate a failed worker.");
    }
    private sealed class DiagnosticFaultWorker : BackgroundService {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)=>Task.FromException(new InvalidOperationException("fixture worker crash",new IOException("fixture inner failure")));
    }
    private sealed class ThrowingLogger : ILogger<GuardedHostedService> {
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter)=>throw new IOException("fixture Windows logger failure");
    }
}
