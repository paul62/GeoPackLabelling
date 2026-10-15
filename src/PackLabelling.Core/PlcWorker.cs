using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class PlcWorker(PlcOptions options, Func<IPlcTransport> factory, RuntimeState state) : BackgroundService {
    private sealed record WriteItem(PlcCommand Command, CancellationToken Token, TaskCompletionSource Completion);
    private readonly Channel<WriteItem> _commands = Channel.CreateBounded<WriteItem>(new BoundedChannelOptions(32) {
        SingleReader=true, FullMode=BoundedChannelFullMode.Wait
    });
    public string Id => options.Id;
    public async Task WriteAsync(PlcCommand command, CancellationToken ct) {
        if(state.Frame(Id) is null) throw new IOException($"ПЛК {Id}: нет связи.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(new(command,ct,completion),ct);
        await completion.Task.WaitAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        int reconnect=300;
        try {
            while(!stoppingToken.IsCancellationRequested) {
                await using var transport=factory();
                try {
                    await IoAsync(ct=>transport.ConnectAsync(ct),transport,stoppingToken,options.ConnectTimeoutMs);
                    while(!stoppingToken.IsCancellationRequested) {
                        for(int i=0;i<8 && _commands.Reader.TryRead(out var item);i++) {
                            if(item.Token.IsCancellationRequested) { item.Completion.TrySetCanceled(item.Token); continue; }
                            try {
                                using var linked=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,item.Token);
                                await IoAsync(ct=>transport.WriteAsync(item.Command,ct),transport,linked.Token);
                                item.Completion.TrySetResult();
                            } catch(Exception ex) { item.Completion.TrySetException(ex); throw; }
                        }
                        PlcFrame? frame=null;
                        await IoAsync(async ct=>{frame=await transport.ReadAsync(ct);},transport,stoppingToken);
                        state.Plc(Id,frame);
                        reconnect=300;
                        await Task.Delay(options.PollMs,stoppingToken);
                    }
                } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
                  catch(Exception ex) {
                    bool wasOnline=state.Frame(Id) is not null;
                    state.Plc(Id,null,ex.Message);
                    if(wasOnline) state.Log(Id,"Связь потеряна: "+ex.Message,"Ошибка");
                    while(_commands.Reader.TryRead(out var item)) item.Completion.TrySetException(new IOException("Связь с ПЛК прервана.",ex));
                    await Task.Delay(reconnect,stoppingToken);
                    reconnect=Math.Min(reconnect*2,5000);
                }
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            state.Plc(Id,null,"Служба остановлена");
            _commands.Writer.TryComplete();
            while(_commands.Reader.TryRead(out var item)) item.Completion.TrySetCanceled(stoppingToken);
        }
    }
    private async Task IoAsync(Func<CancellationToken,Task> operation, IPlcTransport transport, CancellationToken host, int? timeoutMs=null) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(host);
        timeout.CancelAfter(timeoutMs??options.IoTimeoutMs);
        using var abort=timeout.Token.Register(transport.Abort);
        var task=operation(timeout.Token);
        try { await task.WaitAsync(timeout.Token); }
        catch {
            transport.Abort();
            // Observe a late fault even if the third-party connect method ignores cancellation.
            _=task.ContinueWith(t=>{_=t.Exception;transport.Abort();},TaskScheduler.Default);
            throw;
        }
    }
}
public sealed class PlcBus(IEnumerable<PlcWorker> workers,RuntimeState state) {
    private readonly Dictionary<string,PlcWorker> _workers=workers.ToDictionary(w=>w.Id);
    public Task WriteAsync(string id,PlcCommand command,CancellationToken ct)=>_workers[id].WriteAsync(command,ct);
    public async Task WaitAsync(string id,Func<PlcFrame,bool> predicate,int timeoutMs,CancellationToken ct) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeoutMs);
        try {
            while(true) {
                var frame=state.Frame(id)??throw new IOException($"ПЛК {id}: нет связи.");
                if(frame.Fault) throw new IOException($"ПЛК {id}: авария.");
                if(predicate(frame))return;
                await Task.Delay(50,deadline.Token);
            }
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new TimeoutException($"ПЛК {id}: нет подтверждения."); }
    }
}
