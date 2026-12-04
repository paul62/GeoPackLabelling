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
    private readonly PlcTraceBuffer? _trace;
    private readonly HashSet<byte> _runCodes,_stopCodes,_startupCodes;
    private readonly CancellationTokenSource _abort=new();
    private int _aborted;
    private bool _connected;
    public PlcCpuStatus CpuStatus {get;private set;}=new(PlcCpuMode.Unknown);
    public S7Transport(PlcOptions options,IS7ByteAccess? access=null,PlcTraceBuffer? trace=null,Action<string,PlcDbSnapshot>? snapshotRead=null) {
        options.ValidateConnection();(_runCodes,_stopCodes,_startupCodes)=options.S7.ReadCpuModeCodes();
        _options=options;_bytes=access??new S7NetBytes(options);_trace=trace;
        _protocol=new(options,ReadBytesAsync,WriteBytesAsync,WriteBitAsync);
        if(PlcAreas.HasSecond(options)) {
            int db=options.S7.PalletSide2DbNumber!.Value;
            _second=new(options,(offset,count,ct)=>{Connected();return IoAsync(token=>ReadDbAsync(db,offset,count,token),ct);},
                (offset,data,ct)=>{Connected();return IoAsync(token=>WriteDbAsync(db,offset,data,token),ct);},
                (_,_,_,_)=>throw new InvalidOperationException("У области линии нет ручных выходов."));
        }
        if(snapshotRead is not null) {
            _protocol.SnapshotRead=value=>snapshotRead(options.Id,value);
            if(_second is not null)_second.SnapshotRead=value=>snapshotRead(PlcAreas.SecondId(options.Id),value);
        }
    }
    public async Task ConnectAsync(CancellationToken ct) {
        await IoAsync(async token=>{
            string connection=$"{_options.EndpointUrl} · {_options.S7.Cpu} · rack {_options.S7.Rack} · slot {_options.S7.Slot}";
            await TraceAsync("Подключение S7",connection,async () => {await _bytes.OpenAsync(token);return true;},acknowledgement:"Сеанс S7 открыт");
            await ReadCpuCoreAsync(token);
            await ValidateHeaderAsync(_options.S7.DbNumber,token);
            return true;
        },ct,_options.ConnectTimeoutMs);
        _connected=true;
        try {
            await _protocol.ValidateInitialValuesAsync(ct);
            if(_second is not null) {
                await IoAsync(async token=>{await ValidateHeaderAsync(_options.S7.PalletSide2DbNumber!.Value,token);return true;},ct);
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
            byte? code=await TraceAsync("Режим ЦПУ","SZL 0x0424",()=>_bytes.ReadCpuStatusAsync(ct),
                response:value=>value is {} status?[status]:[],acknowledgement:"Код режима ЦПУ");
            var mode=code switch {
                {} value when _runCodes.Contains(value)=>PlcCpuMode.Run,
                {} value when _stopCodes.Contains(value)=>PlcCpuMode.Stop,
                {} value when _startupCodes.Contains(value)=>PlcCpuMode.Startup,
                _=>PlcCpuMode.Unknown
            };
            CpuStatus=new(mode,DateTimeOffset.UtcNow,mode==PlcCpuMode.Unknown?"Код режима ЦПУ отсутствует или не задан в настройках.":null,code);
        } catch(Exception ex) when(ex is NotSupportedException or S7.Net.PlcException or IndexOutOfRangeException) {
            CpuStatus=new(PlcCpuMode.Unknown,DateTimeOffset.UtcNow,ex.Message);
        }
    }
    public Task<PlcFrame> ReadAreaAsync(byte area,CancellationToken ct)=>area switch {0=>_protocol.ReadAsync(ct),1 when _second is not null=>_second.ReadAsync(ct),_=>throw new ArgumentException("Неизвестная область ПЛК.")};
    public Task WriteAsync(PlcCommand command,CancellationToken ct)=>WriteAsync(command,null,ct);
    public Task WriteAsync(PlcCommand command,Action? beforeCommit,CancellationToken ct)=>command.Area switch {
        0=>_protocol.WriteAsync(command,ct,beforeCommit),
        1 when _second is not null=>_second.WriteAsync(command,ct,beforeCommit),
        _=>throw new ArgumentException("Неизвестная область ПЛК.")
    };
    public Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct)=>status.Area switch {0=>_protocol.PublishPcStatusAsync(status,ct),1 when _second is not null=>_second.PublishPcStatusAsync(status,ct),_=>throw new ArgumentException("Неизвестная область ПЛК.")};
    public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct)=>_protocol.SetServiceOutputAsync(name,active,ct);
    public Task<LabellerUdtValue> ReadLabellerSettingsAsync(CancellationToken ct)=>_protocol.ReadSettingsAsync(ct);
    public Task<LabellerUdtValue> ReadLabellerDiagnosticsAsync(CancellationToken ct)=>_protocol.ReadDiagnosticsAsync(ct);
    public Task<uint> WriteLabellerSettingsAsync(LabellerUdtValue value,uint revision,uint epoch,CancellationToken ct)=>_protocol.WriteSettingsAsync(value,revision,epoch,ct);

    private void Connected() {if(!_connected||Volatile.Read(ref _aborted)!=0)throw new IOException("S7 transport is not connected.");}
    private Task<byte[]> ReadBytesAsync(int offset,int count,CancellationToken ct) {
        Connected();return IoAsync(token=>ReadDbAsync(_options.S7.DbNumber,offset,count,token),ct);
    }
    private Task WriteBytesAsync(int offset,byte[] bytes,CancellationToken ct) {
        Connected();return IoAsync(token=>WriteDbAsync(_options.S7.DbNumber,offset,bytes,token),ct);
    }
    private Task WriteBitAsync(int offset,int bit,bool active,CancellationToken ct) {
        Connected();
        string address=$"DB{_options.S7.DbNumber}.DBX{offset}.{bit} = {(active?1:0)}";
        return IoAsync(token=>TraceAsync("Запись бита",address,async ()=>{
            await _bytes.WriteBitAsync(offset,bit,active,token);return true;
        },request:[active?(byte)1:(byte)0],acknowledgement:"Запись подтверждена"),ct);
    }
    private async Task ValidateHeaderAsync(int db,CancellationToken ct) {
        var header=await ReadDbAsync(db,0,28,ct);
        try { S7NativeCodec.ValidateHeader(header); }
        catch(InvalidDataException ex) {
            throw new InvalidDataException($"DB{db}, заголовок. Получено {Convert.ToHexString(header)}, ожидалось {Convert.ToHexString(S7NativeCodec.ExpectedHeader())}. {ex.Message}",ex);
        }
    }
    private Task<byte[]> ReadDbAsync(int db,int offset,int length,CancellationToken ct) =>
        TraceAsync("Чтение DB",$"DB{db}.DBB{offset} · {length} байт",
            ()=>db==_options.S7.DbNumber?_bytes.ReadAsync(offset,length,ct):_bytes.ReadDbAsync(db,offset,length,ct),
            response:bytes=>bytes);

    private Task<bool> WriteDbAsync(int db,int offset,byte[] bytes,CancellationToken ct) =>
        TraceAsync("Запись DB",$"DB{db}.DBB{offset} · {bytes.Length} байт",async ()=>{
            if(db==_options.S7.DbNumber)await _bytes.WriteAsync(offset,bytes,ct);
            else await _bytes.WriteDbAsync(db,offset,bytes,ct);
            return true;
        },request:bytes,acknowledgement:"Запись подтверждена");

    private async Task<T> TraceAsync<T>(string operation,string detail,Func<Task<T>> action,
        byte[]? request=null,Func<T,byte[]>? response=null,string? acknowledgement=null) {
        if(_trace is null) return await action();
        long sequence=_trace.Add(_options,PlcTraceDirection.Tx,operation,detail,request);
        try {
            T result=await action();
            _trace.Add(_options,PlcTraceDirection.Rx,operation,
                acknowledgement is null?detail:$"{detail} · {acknowledgement}",response?.Invoke(result),sequence);
            return result;
        } catch(Exception ex) {
            var cause=ex.GetBaseException();
            string error=ex is OperationCanceledException?"Операция отменена или истёк тайм-аут":
                cause==ex?ex.Message:$"{ex.Message} · {cause.Message}";
            _trace.Add(_options,PlcTraceDirection.Error,operation,$"{detail} · {error}",requestSequence:sequence);
            throw;
        }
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

