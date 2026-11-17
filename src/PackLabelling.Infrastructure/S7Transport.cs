using PackLabelling.Contracts;
using PackLabelling.Core;
using S7Plc = S7.Net.Plc;
using S7CpuType = S7.Net.CpuType;

namespace PackLabelling.Infrastructure;

public interface IS7ByteAccess : IDisposable {
    Task<byte?> ReadCpuStatusAsync(CancellationToken ct)=>Task.FromResult<byte?>(null);
    Task OpenAsync(CancellationToken ct);
    Task<byte[]> ReadAsync(int offset,int count,CancellationToken ct);
    Task WriteAsync(int offset,byte[] bytes,CancellationToken ct);
    Task WriteBitAsync(int offset,int bit,bool value,CancellationToken ct);
    Task<byte[]> ReadDbAsync(int db,int offset,int count,CancellationToken ct)=>throw new NotSupportedException("S7 multi-DB read is not supported.");
    Task WriteDbAsync(int db,int offset,byte[] bytes,CancellationToken ct)=>throw new NotSupportedException("S7 multi-DB write is not supported.");
    void Abort();
}

public sealed class S7Transport : IPlcTransport {
    private readonly PlcOptions _options;
    private readonly IS7ByteAccess _bytes;
    private readonly S7Protocol _protocol;
    private readonly S7Protocol? _second;
    private readonly CancellationTokenSource _abort=new();
    private int _aborted;
    private bool _connected;
    public PlcCpuStatus CpuStatus {get;private set;}=new(PlcCpuMode.Unknown);
    public S7Transport(PlcOptions options,IS7ByteAccess? access=null) {
        options.ValidateConnection();_options=options;_bytes=access??new S7NetBytes(options);
        _protocol=new(options,ReadBytesAsync,WriteBytesAsync,WriteBitAsync);
        if(PlcAreas.HasSecond(options)) {
            int db=options.S7.PalletSide2DbNumber!.Value;
            _second=new(options,(offset,count,ct)=>{Connected();return IoAsync(token=>_bytes.ReadDbAsync(db,offset,count,token),ct);},
                (offset,data,ct)=>{Connected();return IoAsync(async token=>{await _bytes.WriteDbAsync(db,offset,data,token);return true;},ct);},
                (_,_,_,_)=>throw new InvalidOperationException("У области линии нет ручных выходов."));
        }
    }
    public async Task ConnectAsync(CancellationToken ct) {
        await IoAsync(async token=>{await _bytes.OpenAsync(token);await ReadCpuCoreAsync(token);S7NativeCodec.ValidateHeader(await _bytes.ReadAsync(0,28,token));return true;},ct,_options.ConnectTimeoutMs);
        _connected=true;
        try {
            await _protocol.ValidateInitialValuesAsync(ct);
            if(_second is not null) {
                S7NativeCodec.ValidateHeader(await IoAsync(token=>_bytes.ReadDbAsync(_options.S7.PalletSide2DbNumber!.Value,0,28,token),ct));
                await _second.ValidateInitialValuesAsync(ct);
            }
        }catch{Abort();throw;}
    }
    public Task<PlcFrame> ReadAsync(CancellationToken ct)=>_protocol.ReadAsync(ct);
    public async Task PollCpuStatusAsync(CancellationToken ct) {
        Connected();await IoAsync(async token=>{await ReadCpuCoreAsync(token);return true;},ct);
    }
    private async Task ReadCpuCoreAsync(CancellationToken ct) {
        try {
            byte? code=await _bytes.ReadCpuStatusAsync(ct);
            CpuStatus=new(code switch{0x08=>PlcCpuMode.Run,0x04=>PlcCpuMode.Stop,_=>PlcCpuMode.Unknown},DateTimeOffset.UtcNow,
                code is 0x08 or 0x04?null:"CPU не предоставил известный режим RUN/STOP.",code);
        } catch(Exception ex) when(ex is NotSupportedException or S7.Net.PlcException or IndexOutOfRangeException) {
            CpuStatus=new(PlcCpuMode.Unknown,DateTimeOffset.UtcNow,ex.Message);
        }
    }
    public Task<PlcFrame> ReadAreaAsync(byte area,CancellationToken ct)=>area switch {0=>_protocol.ReadAsync(ct),1 when _second is not null=>_second.ReadAsync(ct),_=>throw new ArgumentException("Неизвестная область ПЛК.")};
    public Task WriteAsync(PlcCommand command,CancellationToken ct)=>command.Area switch {0=>_protocol.WriteAsync(command,ct),1 when _second is not null=>_second.WriteAsync(command,ct),_=>throw new ArgumentException("Неизвестная область ПЛК.")};
    public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct)=>status.Area switch {0=>_protocol.PublishPcStatusAsync(status,ct),1 when _second is not null=>_second.PublishPcStatusAsync(status,ct),_=>throw new ArgumentException("Неизвестная область ПЛК.")};
    public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct)=>_protocol.SetServiceOutputAsync(name,active,ct);
    public Task<LabellerUdtValue> ReadLabellerSettingsAsync(CancellationToken ct)=>_protocol.ReadSettingsAsync(ct);
    public Task<LabellerUdtValue> ReadLabellerDiagnosticsAsync(CancellationToken ct)=>_protocol.ReadDiagnosticsAsync(ct);
    public Task<uint> WriteLabellerSettingsAsync(LabellerUdtValue value,uint revision,uint epoch,CancellationToken ct)=>_protocol.WriteSettingsAsync(value,revision,epoch,ct);

    private void Connected() {if(!_connected||Volatile.Read(ref _aborted)!=0)throw new IOException("S7 transport is not connected.");}
    private Task<byte[]> ReadBytesAsync(int offset,int count,CancellationToken ct) {
        Connected();return IoAsync(token=>_bytes.ReadAsync(offset,count,token),ct);
    }
    private Task WriteBytesAsync(int offset,byte[] bytes,CancellationToken ct) {
        Connected();return IoAsync(async token=>{await _bytes.WriteAsync(offset,bytes,token);return true;},ct);
    }
    private Task WriteBitAsync(int offset,int bit,bool active,CancellationToken ct) {
        Connected();return IoAsync(async token=>{await _bytes.WriteBitAsync(offset,bit,active,token);return true;},ct);
    }
    private async Task<T> IoAsync<T>(Func<CancellationToken,Task<T>> operation,CancellationToken ct,int? timeout=null) {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct,_abort.Token);deadline.CancelAfter(timeout??_options.IoTimeoutMs);
        using var registration=deadline.Token.UnsafeRegister(_=>Abort(),null);
        try{return await operation(deadline.Token).WaitAsync(deadline.Token);}catch{Abort();throw;}
    }
    public void Abort() {if(Interlocked.Exchange(ref _aborted,1)!=0)return;_connected=false;try{_abort.Cancel();}finally{_bytes.Abort();}}
    public ValueTask DisposeAsync(){Abort();_bytes.Dispose();return ValueTask.CompletedTask;}

    private sealed class S7NetBytes : IS7ByteAccess {
        private readonly S7Plc _client;
        private readonly int _db;
        public S7NetBytes(PlcOptions options) {
            var uri=new Uri(options.EndpointUrl);_db=options.S7.DbNumber;
            _client=new(options.S7.Cpu=="S71200"?S7CpuType.S71200:S7CpuType.S71500,uri.Host.Trim('[',']'),uri.Port,options.S7.Rack,options.S7.Slot){
                ReadTimeout=options.IoTimeoutMs,WriteTimeout=options.IoTimeoutMs};
        }
        public Task OpenAsync(CancellationToken ct)=>_client.OpenAsync(ct);
        public async Task<byte?> ReadCpuStatusAsync(CancellationToken ct)=>(byte)await _client.ReadStatusAsync(ct);
        public Task<byte[]> ReadAsync(int offset,int count,CancellationToken ct)=>_client.ReadBytesAsync(S7.Net.DataType.DataBlock,_db,offset,count,ct);
        public Task WriteAsync(int offset,byte[] bytes,CancellationToken ct)=>_client.WriteBytesAsync(S7.Net.DataType.DataBlock,_db,offset,bytes,ct);
        public Task WriteBitAsync(int offset,int bit,bool value,CancellationToken ct)=>_client.WriteBitAsync(S7.Net.DataType.DataBlock,_db,offset,bit,value,ct);
        public Task<byte[]> ReadDbAsync(int db,int offset,int count,CancellationToken ct)=>_client.ReadBytesAsync(S7.Net.DataType.DataBlock,db,offset,count,ct);
        public Task WriteDbAsync(int db,int offset,byte[] bytes,CancellationToken ct)=>_client.WriteBytesAsync(S7.Net.DataType.DataBlock,db,offset,bytes,ct);
        public void Abort()=>_client.Close();
        public void Dispose()=>((IDisposable)_client).Dispose();
    }
}

