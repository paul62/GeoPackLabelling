using System.IO.Pipes;
using System.Security.Principal;
using PackLabelling.Contracts;
namespace PackLabelling.WinForms;
internal sealed class EquipmentClient(string pipeName,bool formTest=false,bool readOnly=false) : IDisposable {
    private readonly FormDemoData? _formTest=formTest?new():null;
    public bool IsFormTest=>_formTest is not null;
    private readonly SemaphoreSlim _gate=new(1,1);
    private NamedPipeClientStream? _pipe;
    public event Action<UiSnapshot>? SnapshotReceived;
    public event Action<bool>? ConnectionChanged;
    private bool _online;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,LabelPreviewImage> _images=new();
    private readonly Dictionary<Guid,DateTimeOffset> _retry=new();
    public event Action? PreviewReceived;
    internal async Task<PreviewPrinterChoice[]> ListPreviewPrintersAsync(CancellationToken ct) {
        var reply=await SendIndependentAsync(CommandKind.ListPreviewPrinters,5000,ct);
        return reply.Accepted&&reply.PreviewPrinters is {} printers?printers:throw new InvalidDataException("Список принтеров недоступен.");
    }
    internal async Task PrintPreviewAsync(MarkerId printer,LabelPreviewImage preview,CancellationToken ct) {
        var reply=await SendIndependentAsync(new UiRequest(Guid.NewGuid(),CommandKind.PrintPreviewImage,Marker:printer,PreviewToPrint:preview),21000,ct);
        if(!reply.Accepted)throw new IOException(reply.Message);
    }
    public LabelPreviewImage? CachedPreview(Guid id)=>_images.GetValueOrDefault(id);
    internal async Task<ProductData?> ReadCurrentErpBatchAsync(CancellationToken ct) {
        var reply=await SendIndependentAsync(CommandKind.ReadCurrentErpBatch,4500,ct);
        if(!reply.Accepted)throw new InvalidDataException(reply.Message);
        return reply.CurrentErpBatch;
    }
    internal async Task<DatabaseConnectionChecks?> CheckDatabaseConnectionsAsync(CancellationToken ct) {
        var reply=await SendIndependentAsync(CommandKind.CheckDatabaseConnections,5500,ct);
        return reply.Accepted?reply.DatabaseConnections:null;
    }
    internal async Task<PrintedRollReconciliation> ReconcilePrintedRollsAsync(PrintedRollBatch batch,bool send,CancellationToken ct) {
        var request=new UiRequest(Guid.NewGuid(),send?CommandKind.SendPrintedRolls:CommandKind.ReconcilePrintedRolls,
            ProductEkn:batch.Ekn,BatchNumber:batch.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),BatchDate:batch.Date);
        var reply=await SendIndependentAsync(request,130000,ct);
        SnapshotReceived?.Invoke(reply.Snapshot);
        return reply.Accepted&&reply.PrintedRolls is {} result?result:throw new InvalidDataException(reply.Message);
    }
    private Task<UiReply> SendIndependentAsync(CommandKind kind,int timeoutMs,CancellationToken ct)=>
        SendIndependentAsync(new UiRequest(Guid.NewGuid(),kind),timeoutMs,ct);
    private async Task<UiReply> SendIndependentAsync(UiRequest request,int timeoutMs,CancellationToken ct) {
        RequireAllowed(request.Kind);
        if(_formTest is not null)return _formTest.Handle(request);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(timeout.Token);
        await PipeWire.WriteAsync(pipe,request,timeout.Token);
        var reply=await PipeWire.ReadAsync<UiReply>(pipe,timeout.Token);
        if(reply.Id!=request.Id)throw new InvalidDataException("Ответ службы не соответствует запросу.");
        return reply;
    }
    internal async Task ChangePipeAsync(string newName,CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {
            if(pipeName==newName)return;
            pipeName=newName;
            _pipe?.Dispose();
            _pipe=null;
            if(_online){_online=false;ConnectionChanged?.Invoke(false);}
        } finally {_gate.Release();}
    }
    internal async Task<LabelPreviewImage?> ReadScreenSaverPreviewAsync(MarkerId marker,string productCode,Guid? jobId,CancellationToken ct) {
        var request=jobId is {} job
            ?new UiRequest(Guid.NewGuid(),CommandKind.Preview,JobId:job)
            :new UiRequest(Guid.NewGuid(),CommandKind.ReadSelectedTemplatePreview,marker,productCode);
        // Keep snapshot polling responsive while a label is rendered.
        var reply=await SendIndependentAsync(request,10000,ct);
        return reply.Accepted&&reply.Preview is {Png:not null} image&&image.Info.Marker==marker
            &&image.Info.ProductCode==productCode&&(jobId is null||image.Info.JobId==jobId)?image:null;
    }

    public async Task<LabelPreviewImage> GetPreviewAsync(Guid id,CancellationToken ct) {
        if(_images.TryGetValue(id,out var cached))return cached;
        var reply=await SendAsync(new(Guid.NewGuid(),CommandKind.Preview,JobId:id),ct);
        if(!reply.Accepted || reply.Preview is null)throw new InvalidDataException(reply.Message);
        var image=reply.Preview;
        if(image.Info.JobId!=id || (image.Png is not null && (image.Png.Length>LabelIdentity.MaximumPngBytes || LabelIdentity.Hash(image.Png)!=image.Info.PngSha256)))
            throw new InvalidDataException("Изображение не соответствует заданию.");
        _images[id]=image;
        if(_images.Count>16)foreach(var key in _images.Keys.Where(k=>k!=id).Take(_images.Count-16))_images.TryRemove(key,out _);
        PreviewReceived?.Invoke();return image;
    }
    public async Task<UiReply> SendAsync(UiRequest request,CancellationToken ct) {
        RequireAllowed(request.Kind);
        if(_formTest is not null) {
            ct.ThrowIfCancellationRequested();var reply=_formTest.Handle(request);
            if(!_online){_online=true;ConnectionChanged?.Invoke(true);}
            SnapshotReceived?.Invoke(reply.Snapshot);return reply;
        }
        // A periodic snapshot must not time out while an ERP request owns the pipe.
        await _gate.WaitAsync(ct);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Kind==CommandKind.ListWindowsPrinters?5000:request.Kind is CommandKind.GetEquipmentSettings or CommandKind.SaveEquipmentSettings or CommandKind.ListLocalArticles or CommandKind.ListArticleTemplates or CommandKind.CreateManualArticle or CommandKind.ReadArticleForEdit or CommandKind.UpdateLocalArticle or CommandKind.DeleteLocalArticle or CommandKind.SaveApplicationSettings?15000:
            request.Kind==CommandKind.Print?21000:
            request.Kind is CommandKind.Preview or CommandKind.ReadArticlePreview or CommandKind.ReadSelectedTemplatePreview or CommandKind.SelectProduct or CommandKind.LookupBatchProduct or CommandKind.ConfirmBatchProduct or CommandKind.AddLocalBatch or CommandKind.SelectManualBatch?10000:3000);
        try {
            if(_pipe is null||!_pipe.IsConnected) {
                _pipe?.Dispose();_pipe=new(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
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
    private void RequireAllowed(CommandKind kind) {
        if(readOnly&&kind is not (CommandKind.Snapshot or CommandKind.Preview or CommandKind.ReadSelectedTemplatePreview))
            throw new InvalidOperationException("Заставка доступна только для просмотра.");
    }

    public Task PollAsync(CancellationToken ct)=>!readOnly&&_formTest is null
        ?Task.WhenAll(PollSnapshotsAsync(ct),WatchOperatorInterfaceAsync(ct))
        :PollSnapshotsAsync(ct);

    private async Task WatchOperatorInterfaceAsync(CancellationToken ct) {
        while(!ct.IsCancellationRequested) {
            try {
                var server=pipeName;
                await using var pipe=new NamedPipeClientStream(".",server,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
                using(var handshake=CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                    handshake.CancelAfter(3000);
                    await pipe.ConnectAsync(handshake.Token);
                    var request=new UiRequest(Guid.NewGuid(),CommandKind.OperatorPresence);
                    await PipeWire.WriteAsync(pipe,request,handshake.Token);
                    var reply=await PipeWire.ReadAsync<UiReply>(pipe,handshake.Token);
                    if(reply.Id!=request.Id||!reply.Accepted)throw new IOException("Служба не приняла подключение окна.");
                }
                using var connectionStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var closing=pipe.ReadAsync(new byte[1],connectionStop.Token).AsTask();
                try {
                    while(!closing.IsCompleted&&server==pipeName)
                        await Task.WhenAny(closing,Task.Delay(500,ct)).WaitAsync(ct);
                } finally {
                    connectionStop.Cancel();
                    await closing;
                }
            } catch(OperationCanceledException) when(ct.IsCancellationRequested) {break;}
            catch(Exception ex) when(ex is IOException or OperationCanceledException or TimeoutException or InvalidDataException) {}
            try {await Task.Delay(500,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested) {break;}
        }
    }

    private async Task PollSnapshotsAsync(CancellationToken ct) {
        if(_formTest is not null) {
            while(!ct.IsCancellationRequested) {
                try {
                    var reply=await SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),ct);
                    foreach(var preview in readOnly?[]:reply.Snapshot.Previews??[])if(!_images.ContainsKey(preview.JobId))await GetPreviewAsync(preview.JobId,ct);
                    await Task.Delay(250,ct);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            }
            return;
        }
        int retry=500;
        while(!ct.IsCancellationRequested) {
            try {
                var reply=await SendAsync(new(Guid.NewGuid(),CommandKind.Snapshot),ct);
                foreach(var preview in readOnly?[]:reply.Snapshot.Previews??[]) {
                    if(_images.ContainsKey(preview.JobId) || (_retry.TryGetValue(preview.JobId,out var at) && at>DateTimeOffset.UtcNow))continue;
                    try{await GetPreviewAsync(preview.JobId,ct);_retry.Remove(preview.JobId);}
                    catch(Exception) when(!ct.IsCancellationRequested){_retry[preview.JobId]=DateTimeOffset.UtcNow.AddSeconds(5);}
                }
                if(_retry.Count>32)_retry.Clear();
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

