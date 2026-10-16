using System.IO.Pipes;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class EquipmentClient(string pipeName) : IDisposable {
    private readonly SemaphoreSlim _gate=new(1,1);
    private NamedPipeClientStream? _pipe;
    public event Action<UiSnapshot>? SnapshotReceived;
    public event Action<bool>? ConnectionChanged;
    private bool _online;
    public async Task<UiReply> SendPreviewAsync(MarkerId marker,CancellationToken ct) {
        // Dedicated connection: the 250 ms snapshot poll must not wait for rendering.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        var request=new UiRequest(Guid.NewGuid(),CommandKind.Preview,marker);
        await PipeWire.WriteAsync(pipe,request,timeout.Token);
        var reply=await PipeWire.ReadAsync<UiReply>(pipe,timeout.Token);
        if(reply.Id!=request.Id)throw new InvalidDataException("IPC correlation mismatch.");
        return reply;
    }
    public async Task<UiReply> SendAsync(UiRequest request,CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(3000);
        await _gate.WaitAsync(timeout.Token);
        try {
            if(_pipe is null||!_pipe.IsConnected) {
                _pipe?.Dispose();_pipe=new(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
                await _pipe.ConnectAsync(timeout.Token);
            }
            await PipeWire.WriteAsync(_pipe,request,timeout.Token);
            var reply=await PipeWire.ReadAsync<UiReply>(_pipe,timeout.Token);
            if(reply.Id!=request.Id)throw new InvalidDataException("IPC correlation mismatch.");
            if(!_online){_online=true;ConnectionChanged?.Invoke(true);}
            SnapshotReceived?.Invoke(reply.Snapshot);
            return reply;
        } catch {
            _pipe?.Dispose();_pipe=null;
            if(_online){_online=false;ConnectionChanged?.Invoke(false);}
            throw;
        } finally{_gate.Release();}
    }
    public async Task PollAsync(CancellationToken ct) {
        int retry=500;
        while(!ct.IsCancellationRequested) {
            try {
                await SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),ct);
                retry=500;await Task.Delay(250,ct);
            } catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
              catch(Exception) {
                ConnectionChanged?.Invoke(false);
                try{await Task.Delay(retry,ct);}catch(OperationCanceledException){break;}
                retry=Math.Min(retry*2,5000);
            }
        }
    }
    public void Dispose(){_pipe?.Dispose();}
}
