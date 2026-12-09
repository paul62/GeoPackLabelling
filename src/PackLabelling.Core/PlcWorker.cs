using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed class PlcWorker(PlcOptions options, Func<IPlcTransport> factory, RuntimeState state) : BackgroundService {
    private sealed record WriteItem(PlcCommand? Command,string? OutputName,bool OutputState,PlcPermit Permit,CancellationToken Token,TaskCompletionSource Completion,Action? BeforeCommit=null);
    private readonly PlcLivenessMonitor _liveness=new(options,state.Clock);
    private readonly PlcLivenessMonitor _secondLiveness=new(options,state.Clock);
    private string LogicalId(byte area)=>area==0?Id:PlcAreas.HasSecond(options)&&area==1?PlcAreas.SecondId(Id):throw new ArgumentException("Unknown PLC area.");
    private readonly Channel<WriteItem> _commands = Channel.CreateBounded<WriteItem>(new BoundedChannelOptions(32) {
        SingleReader=true, FullMode=BoundedChannelFullMode.Wait
    });
    public string Id => options.Id;
    public async Task WriteAsync(PlcCommand command,CancellationToken ct,PlcPermit? expected=null,Action? beforeCommit=null) {
        var permit=state.RequirePlc(LogicalId(command.Area),expected?.Generation,expected?.Frame.RunEpoch);
        if(command.ExpectedRunEpoch!=0&&command.ExpectedRunEpoch!=permit.Frame.RunEpoch)
            throw new IOException($"ПЛК {Id}: изменился номер запуска.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(new(command with {ExpectedRunEpoch=permit.Frame.RunEpoch},null,false,permit,ct,completion,beforeCommit),ct);
        await completion.Task.WaitAsync(ct);
    }
    public async Task SetServiceOutputAsync(string name,bool active,CancellationToken ct) {
        var permit=state.RequirePlc(Id);
        if(!state.ServiceWriteValid(Id,permit.Generation,permit.Frame.RunEpoch))
            throw new InvalidOperationException("Сервисный режим отключён или оборудование занято.");
        if(!permit.Frame.ServiceOutputs.Any(x=>x.Name==name))
            throw new InvalidOperationException("Сервисный выход отсутствует: "+name);
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(new(null,name,active,permit,ct,completion),ct);
        await completion.Task.WaitAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        int reconnect=300;
        bool checkStartupFault=options.Role is PlcRole.RollApplicator or PlcRole.PalletSide1Applicator or PlcRole.PalletSide2Applicator;
        try {
            while(!stoppingToken.IsCancellationRequested) {
                IPlcTransport? current=null;
                try {
                    await using var transport=factory();current=transport;
                    await IoAsync(ct=>transport.ConnectAsync(ct),transport,stoppingToken,options.ConnectTimeoutMs);
                    UpdateCpu(transport.CpuStatus);
                    long cpuAt=state.Clock.GetTimestamp();
                    _liveness.Reset();_secondLiveness.Reset();
                    while(!stoppingToken.IsCancellationRequested) {
                        // Read before EVERY queued command. Old UI snapshots cannot authorize writes.
                        long cycleStarted=state.Clock.GetTimestamp();
                        if(state.Clock.GetElapsedTime(cpuAt)>=TimeSpan.FromSeconds(1)) {
                            await IoAsync(token=>transport.PollCpuStatusAsync(token),transport,stoppingToken);
                            UpdateCpu(transport.CpuStatus);cpuAt=state.Clock.GetTimestamp();
                        }
                        PlcFrame? frame=null;
                        await IoAsync(async ct=>{frame=await transport.ReadAsync(ct);},transport,stoppingToken);
                        if(transport.CpuStatus.Mode is PlcCpuMode.Stop or PlcCpuMode.Startup)frame=frame! with{ProgramRunning=false};
                        var health=_liveness.Observe(frame!);
                        if(checkStartupFault&&health.Execution==PlcExecutionState.Running) {
                            checkStartupFault=false;
                            if(frame is {Fault:true,Cycle:ApplicatorStep.Fault,HomePosition:true,LabelPresent:false,
                                LabelReady:false,PadContact:false,LowerPosition:false,ServiceModeActive:false}
                                &&frame.FaultCode is not (ApplicatorFault.None or ApplicatorFault.PermissionLost or
                                    ApplicatorFault.InvalidParameters or ApplicatorFault.EpochExhausted)) {
                                // Clear a retained alarm once, before the first command permit.
                                // Leave any interrupted production record for the existing recovery flow.
                                var reset=new PlcCommand(PlcCommandCode.Reset,1,ExpectedRunEpoch:frame.RunEpoch);
                                await IoAsync(ct=>transport.WriteAsync(reset,ct),transport,stoppingToken);
                                await Task.Delay(options.PollMs,stoppingToken);
                                continue;
                            }
                        }
                        state.Plc(Id,frame,health);
                        PlcFrame? second=null;
                        if(PlcAreas.HasSecond(options)) {
                            await IoAsync(async token=>{second=await transport.ReadAreaAsync(1,token);},transport,stoppingToken);
                            if(transport.CpuStatus.Mode is PlcCpuMode.Stop or PlcCpuMode.Startup)second=second! with{ProgramRunning=false};
                            var secondHealth=_secondLiveness.Observe(second!);state.Plc(PlcAreas.SecondId(Id),second,secondHealth);
                        }
                        // The same serial worker publishes status even in pause and during RUN qualification.
                        // It never reuses a production command or requires Ready/no Fault to recover a watchdog.
                        if(frame!.ProgramRunning&&frame.RunEpoch!=0&&!_liveness.WaitingForEcho) {
                            var sent=state.PcStatus(options.Role,_liveness.NextChallenge(frame.Heartbeat),frame.RunEpoch);
                            await IoAsync(ct=>transport.PublishPcStatusAsync(sent,ct),transport,stoppingToken);state.PcStatusSent(Id,sent);_liveness.Sent(sent.Heartbeat,sent.RunEpoch);
                        }
                        if(second is {ProgramRunning:true,RunEpoch:>0}&&!_secondLiveness.WaitingForEcho) {
                            var sent=state.PcStatus(options.Role,_secondLiveness.NextChallenge(second.Heartbeat),second.RunEpoch,1);
                            await IoAsync(ct=>transport.PublishPcStatusAsync(sent,ct),transport,stoppingToken);state.PcStatusSent(PlcAreas.SecondId(Id),sent);_secondLiveness.Sent(sent.Heartbeat,sent.RunEpoch);
                        }
                        reconnect=300;
                        if(_commands.Reader.TryRead(out var item)) {
                            if(item.Token.IsCancellationRequested) { item.Completion.TrySetCanceled(item.Token); }
                            else {
                            try {state.RequirePlc(LogicalId(item.Command?.Area??0),item.Permit.Generation,item.Permit.Frame.RunEpoch);}
                            catch(IOException ex){item.Completion.TrySetException(ex);continue;}
                            try {
                                using var linked=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,item.Token);
                                if(item.OutputName is {} output) {
                                    if(!state.ServiceWriteValid(Id,item.Permit.Generation,item.Permit.Frame.RunEpoch)) {
                                        item.Completion.TrySetException(new InvalidOperationException("Сервисный режим ПЛК отключён до команды."));
                                        continue;
                                    }
                                    await IoAsync(ct=>transport.SetServiceOutputAsync(output,item.OutputState,ct),transport,linked.Token);
                                } else await IoAsync(ct=>transport.WriteAsync(item.Command!,item.BeforeCommit,ct),transport,linked.Token);
                                state.RequirePlc(LogicalId(item.Command?.Area??0),item.Permit.Generation,item.Permit.Frame.RunEpoch);
                                item.Completion.TrySetResult();
                            } catch(PrinterUnavailableException ex) { item.Completion.TrySetException(ex); }
                              catch(Exception ex) { item.Completion.TrySetException(ex); throw; }
                            }
                        }
                        var remaining=TimeSpan.FromMilliseconds(options.PollMs)-state.Clock.GetElapsedTime(cycleStarted);
                        if(remaining>TimeSpan.Zero)await Task.Delay(remaining,stoppingToken);
                    }
                } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
                  catch(Exception ex) {
                    UpdateCpu(ex is InvalidDataException&&current is not null?current.CpuStatus:new(PlcCpuMode.Unknown));
                    _liveness.Reset();_secondLiveness.Reset();
                    state.PlcTrace.Add(options,PlcTraceDirection.Error,"Обмен S7",ex.Message);
                    state.Plc(Id,null,error:ex.Message,protocolError:ex is InvalidDataException);
                    if(PlcAreas.HasSecond(options))state.Plc(PlcAreas.SecondId(Id),null,error:ex.Message,protocolError:ex is InvalidDataException);
                    FailQueued(new IOException("Связь с ПЛК прервана.",ex));
                    await Task.Delay(reconnect,stoppingToken);
                    reconnect=Math.Min(reconnect*2,5000);
                }
            }
        } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
        finally {
            UpdateCpu(new(PlcCpuMode.Unknown));
            state.Plc(Id,null,error:"Служба остановлена");if(PlcAreas.HasSecond(options))state.Plc(PlcAreas.SecondId(Id),null,error:"Служба остановлена");
            _commands.Writer.TryComplete();
            while(_commands.Reader.TryRead(out var item)) item.Completion.TrySetCanceled(stoppingToken);
        }
    }
    private void UpdateCpu(PlcCpuStatus status) {
        state.PlcCpu(Id,status);
        if(PlcAreas.HasSecond(options))state.PlcCpu(PlcAreas.SecondId(Id),status);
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
        catch(PrinterUnavailableException) {throw;}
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
    public Task WriteAsync(string id,PlcCommand command,CancellationToken ct,PlcPermit? permit=null,Action? beforeCommit=null) {
        if(_workers.TryGetValue(id,out var physical))return physical.WriteAsync(command,ct,permit,beforeCommit);
        const string suffix="/side-2";
        if(id.EndsWith(suffix,StringComparison.Ordinal)&&_workers.TryGetValue(id[..^suffix.Length],out physical))return physical.WriteAsync(command with{Area=1},ct,permit,beforeCommit);
        throw new InvalidOperationException("Неизвестный канал ПЛК: "+id);
    }
    public Task SetServiceOutputAsync(string id,string output,bool active,CancellationToken ct)=>_workers[id].SetServiceOutputAsync(output,active,ct);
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


