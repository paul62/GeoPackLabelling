using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace PackLabelling.Core;

public sealed class PrintDeliveryException(string message,bool possiblyDelivered,Exception inner) : IOException(message,inner) {
    public bool PossiblyDelivered { get; }=possiblyDelivered;
}
public sealed class PrintWorker(MarkerOptions options,IPrinterTransport transport,IProductionRepository repository,RuntimeState? state=null) : BackgroundService {
    private sealed record Item(PrintPayload Payload,CancellationToken Token,TaskCompletionSource Completion);
    private readonly Channel<Item> _queue=Channel.CreateBounded<Item>(new BoundedChannelOptions(2) {
        SingleReader=true,FullMode=BoundedChannelFullMode.Wait
    });
    public PackLabelling.Contracts.MarkerId Id=>options.Id;
    public async Task SendAsync(PrintPayload payload,CancellationToken ct) {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _queue.Writer.WriteAsync(new(payload,ct,completion),ct);
        await completion.Task.WaitAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            await foreach(var item in _queue.Reader.ReadAllAsync(stoppingToken)) {
                if(item.Token.IsCancellationRequested) {item.Completion.TrySetCanceled(item.Token);continue;}
                bool sending=false;
                using var operation=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,item.Token);
                try {
                    await repository.SetJobStageAsync(item.Payload.Job.Id,Contracts.JobStage.Sending,null,operation.Token);
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                    timeout.CancelAfter(options.SendTimeoutMs);
                    state?.RequireOperatorInterface();
                    sending=true;
                    await transport.SendAsync(item.Payload.Bytes,item.Payload.Job.Id,item.Payload.WindowsMedia,timeout.Token);
                    await repository.SetJobStageAsync(item.Payload.Job.Id,Contracts.JobStage.Sent,null,operation.Token);
                    item.Completion.TrySetResult();
                } catch(Exception ex) {
                    try {
                        using var save=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await repository.SetJobStageAsync(item.Payload.Job.Id,sending?Contracts.JobStage.Uncertain:Contracts.JobStage.Failed,ex.Message,save.Token);
                    } catch(Exception) { /* The durable Sending stage remains blocked on recovery. */ }
                    item.Completion.TrySetException(new PrintDeliveryException(ex.Message,sending,ex));
                }
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            _queue.Writer.TryComplete();
            while(_queue.Reader.TryRead(out var item))item.Completion.TrySetCanceled(stoppingToken);
        }
    }
}
