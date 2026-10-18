using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class PlcWorker(PlcOptions options, Func<IPlcTransport> factory, RuntimeState state) : BackgroundService {
    private sealed record WriteItem(PlcCommand Command,PlcPermit Permit,CancellationToken Token,TaskCompletionSource Completion);
    private readonly PlcLivenessMonitor _liveness=new(options,state.Clock);
    private readonly Channel<WriteItem> _commands = Channel.CreateBounded<WriteItem>(new BoundedChannelOptions(32) {
        SingleReader=true, FullMode=BoundedChannelFullMode.Wait
    });
    public string Id => options.Id;
    public async Task WriteAsync(PlcCommand command,CancellationToken ct,PlcPermit? expected=null) {
        var permit=state.RequirePlc(Id,expected?.Generation,expected?.Frame.RunEpoch);
        if(command.ExpectedRunEpoch!=0&&command.ExpectedRunEpoch!=permit.Frame.RunEpoch)
            throw new IOException($"ПЛК {Id}: изменился номер запуска.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(new(command with {ExpectedRunEpoch=permit.Frame.RunEpoch},permit,ct,completion),ct);
        await completion.Task.WaitAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        int reconnect=300;
        try {
            while(!stoppingToken.IsCancellationRequested) {
                await using var transport=factory();
                try {
                    await IoAsync(ct=>transport.ConnectAsync(ct),transport,stoppingToken,options.ConnectTimeoutMs);
                    _liveness.Reset();
                    while(!stoppingToken.IsCancellationRequested) {
                        // Read before EVERY queued command. Old UI snapshots cannot authorize writes.
                        PlcFrame? frame=null;
                        await IoAsync(async ct=>{frame=await transport.ReadAsync(ct);},transport,stoppingToken);
                        var health=_liveness.Observe(frame!);
                        state.Plc(Id,frame,health);
                        reconnect=300;
                        if(health.Execution!=PlcExecutionState.Running) {
                            FailQueued(new IOException($"ПЛК {Id}: {health.Error}"));
                        } else if(_commands.Reader.TryRead(out var item)) {
                            if(item.Token.IsCancellationRequested) { item.Completion.TrySetCanceled(item.Token); }
                            else {
                            try {state.RequirePlc(Id,item.Permit.Generation,item.Permit.Frame.RunEpoch);}
                            catch(IOException ex){item.Completion.TrySetException(ex);continue;}
                            try {
                                using var linked=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,item.Token);
                                await IoAsync(ct=>transport.WriteAsync(item.Command,ct),transport,linked.Token);
                                state.RequirePlc(Id,item.Permit.Generation,item.Permit.Frame.RunEpoch);
                                item.Completion.TrySetResult();
                            } catch(Exception ex) { item.Completion.TrySetException(ex); throw; }
                            }
                        }
                        await Task.Delay(options.PollMs,stoppingToken);
                    }
                } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
                  catch(Exception ex) {
                    bool wasOnline=state.Frame(Id) is not null;
                    _liveness.Reset();state.Plc(Id,null,error:ex.Message);
                    if(wasOnline) state.Log(Id,"Связь потеряна: "+ex.Message,"Ошибка");
                    FailQueued(new IOException("Связь с ПЛК прервана.",ex));
                    await Task.Delay(reconnect,stoppingToken);
                    reconnect=Math.Min(reconnect*2,5000);
                }
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            state.Plc(Id,null,error:"Служба остановлена");
            _commands.Writer.TryComplete();
            while(_commands.Reader.TryRead(out var item)) item.Completion.TrySetCanceled(stoppingToken);
        }
    }
    private void FailQueued(Exception error) {
        while(_commands.Reader.TryRead(out var item))item.Completion.TrySetException(error);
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
    public Task WriteAsync(string id,PlcCommand command,CancellationToken ct,PlcPermit? permit=null)=>_workers[id].WriteAsync(command,ct,permit);
    public async Task WaitAsync(string id,Func<PlcFrame,bool> predicate,int timeoutMs,CancellationToken ct,PlcPermit? permit=null) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeoutMs);
        try {
            while(true) {
                var frame=state.RequirePlc(id,permit?.Generation,permit?.Frame.RunEpoch).Frame;
                if(frame.Fault) throw new PlcFaultException(id,frame.FaultCode);
                if(predicate(frame))return;
                await Task.Delay(50,deadline.Token);
            }
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new TimeoutException($"ПЛК {id}: нет подтверждения."); }
    }
}

