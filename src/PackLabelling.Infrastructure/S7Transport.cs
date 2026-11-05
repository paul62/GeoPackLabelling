using System.Buffers.Binary;
using Opc.Ua;
using PackLabelling.Contracts;
using PackLabelling.Core;
using S7Plc = S7.Net.Plc;
using S7CpuType = S7.Net.CpuType;

namespace PackLabelling.Infrastructure;

public interface IS7ByteAccess : IDisposable {
    Task OpenAsync(CancellationToken ct);
    Task<byte[]> ReadAsync(int offset,int count,CancellationToken ct);
    Task WriteAsync(int offset,byte[] bytes,CancellationToken ct);
    Task WriteBitAsync(int offset,int bit,bool value,CancellationToken ct);
    void Abort();
}

// Native S7 is translated into the existing versioned UDT transaction engine in-process.
// The UA SDK used for value containers is MIT; no UA session/server/certificate is created here.
public sealed class S7Transport : IPlcTransport,IOpcUaNodeAccess {
    private readonly PlcOptions _options;
    private readonly IS7ByteAccess _bytes;
    private readonly LabellerUdtCodec _values;
    private readonly OpcUaStructuredProtocol _protocol;
    private readonly CancellationTokenSource _abort=new();
    private int _aborted;
    private bool _connected;
    private static OpcUaNodeAddress A(string id)=>new(){NamespaceUri="urn:packlabelling:s7-native:internal",Identifier="s="+id};

    public S7Transport(PlcOptions options,IS7ByteAccess? access=null) {
        options.ValidateConnection();if(options.Protocol!="S7")throw new ArgumentException("S7 protocol required.");
        _options=options;_bytes=access??new S7NetBytes(options);
        var namespaces=new NamespaceTable();namespaces.Append(LabellerUdtCodec.ModelNamespaceUri);
        _values=new(namespaces,LabellerUdtCodec.Names.Select((n,i)=>new LabellerUdtBinding(n,new NodeId((uint)(1001+i),1),new NodeId((uint)(1501+i),1))));
        var protocolOptions=new PlcOptions{Id=options.Id,Role=options.Role,SnapshotAttempts=options.SnapshotAttempts,
            StructuredNodes=new(){HmiSet=A("HMI_SET"),HmiCmd=A("HMI_CMD"),HmiSts=A("HMI_STS"),HmiDiag=A("HMI_DIAG"),
                SetRevision=A("HMI_SET.SetRevision"),CommandRevision=A("HMI_CMD.CommandRevision"),StatusReadRevision=A("HMI_STS.ReadRevision"),DiagReadRevision=A("HMI_DIAG.ReadRevision")}};
        if(options.Role is not (PlcRole.RollLine or PlcRole.PalletLine))protocolOptions.ServiceIo=new(){
            ServiceModeNode=A("HMI_STS.ServiceModeActive"),
            Inputs=[new(){Name="Дома",Node=A("HMI_STS.HomePosition")},new(){Name="Этикетка",Node=A("HMI_STS.LabelPresent")},
                new(){Name="Подушка",Node=A("HMI_STS.PadContact")},new(){Name="Нижнее положение",Node=A("HMI_STS.LowerPosition")}],
            Outputs=new[]{("Поддув","Blow"),("Вакуум","Vacuum"),("Вперёд","Forward"),("Назад","Back")}.Select(x=>new PlcServiceOutput{
                Name=x.Item1,ReadbackNode=A("HMI_STS."+x.Item2+"Active"),CommandNode=A("HMI_CMD.Manual"+x.Item2)}).ToList()};
        _protocol=new(protocolOptions,this,_values);
    }
    public async Task ConnectAsync(CancellationToken ct) {
        await IoAsync(async token=>{await _bytes.OpenAsync(token);S7NativeCodec.ValidateHeader(await _bytes.ReadAsync(0,28,token));return true;},ct,_options.ConnectTimeoutMs);
        _connected=true;
        try{await _protocol.ValidateInitialValuesAsync(ct);}catch{Abort();throw;}
    }
    public Task<PlcFrame> ReadAsync(CancellationToken ct)=>_protocol.ReadAsync(ct);
    public Task WriteAsync(PlcCommand command,CancellationToken ct)=>_protocol.WriteAsync(command,ct);
    public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct)=>_protocol.SetServiceOutputAsync(name,active,ct);
    public Task<LabellerUdtValue> ReadLabellerSettingsAsync(CancellationToken ct)=>_protocol.ReadSettingsAsync(ct);
    public Task<LabellerUdtValue> ReadLabellerDiagnosticsAsync(CancellationToken ct)=>_protocol.ReadDiagnosticsAsync(ct);
    public Task<uint> WriteLabellerSettingsAsync(LabellerUdtValue value,uint revision,uint epoch,CancellationToken ct)=>_protocol.WriteSettingsAsync(value,revision,epoch,ct);

    private void Connected() {if(!_connected||Volatile.Read(ref _aborted)!=0)throw new IOException("S7 transport is not connected.");}
    async Task<DataValue[]> IOpcUaNodeAccess.ReadAsync(IReadOnlyList<OpcUaNodeAddress> nodes,CancellationToken ct) {
        Connected();var cache=new Dictionary<string,LabellerUdtValue>(StringComparer.Ordinal);var result=new List<DataValue>();
        foreach(var address in nodes) {
            string[] parts=Id(address).Split('.');string root=parts[0];var shape=S7NativeCodec.Shape(root);
            if(!cache.TryGetValue(root,out var value)) {
                value=S7NativeCodec.Decode(root,await IoAsync(token=>_bytes.ReadAsync(shape.Offset,shape.Size,token),ct));cache.Add(root,value);
            }
            result.Add(new DataValue(new Variant(parts.Length==1?(object)_values.Encode(value):value.Fields[parts[1]])));
        }
        return result.ToArray();
    }
    async Task<StatusCode[]> IOpcUaNodeAccess.WriteAsync(IReadOnlyList<OpcUaWrite> values,CancellationToken ct) {
        Connected();
        // Validate the complete request before any write; only SET/CMD and four manual bits are writable.
        var plans=new List<(int Offset,byte[]? Bytes,int Bit,bool Active)>();
        foreach(var value in values) {
            string id=Id(value.Node);string[] parts=id.Split('.');
            if(parts.Length==1&&parts[0] is "HMI_SET" or "HMI_CMD") {
                var decoded=_values.Decode(parts[0],new DataValue(new Variant(value.Value)));
                string revisionField=parts[0]=="HMI_SET"?"SetRevision":"CommandRevision";
                if((decoded.Get<uint>(revisionField)&1)==0)throw new InvalidDataException("A whole S7 UDT payload must carry an odd revision.");
                plans.Add((S7NativeCodec.Shape(parts[0]).Offset,S7NativeCodec.Encode(decoded),0,false));
            } else if(id is "HMI_SET.SetRevision" or "HMI_CMD.CommandRevision" && value.Value is uint revisionValue) {
                var bytes=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,revisionValue);
                plans.Add((S7NativeCodec.Address(parts[0],parts[1]).Byte,bytes,0,false));
            } else if(parts.Length==2&&parts[0]=="HMI_CMD"&&parts[1] is "ManualBlow" or "ManualVacuum" or "ManualForward" or "ManualBack" && value.Value is bool active) {
                var address=S7NativeCodec.Address(parts[0],parts[1]);plans.Add((address.Byte,null,address.Bit,active));
            } else throw new InvalidOperationException("S7 write outside the dedicated SET/CMD interface is forbidden.");
        }
        foreach(var plan in plans)await IoAsync(async token=>{
            if(plan.Bytes is not null)await _bytes.WriteAsync(plan.Offset,plan.Bytes,token);
            else await _bytes.WriteBitAsync(plan.Offset,plan.Bit,plan.Active,token);return true;
        },ct);
        return Enumerable.Repeat(new StatusCode(StatusCodes.Good),values.Count).ToArray();
    }
    private static string Id(OpcUaNodeAddress address)=>address.NamespaceUri=="urn:packlabelling:s7-native:internal"&&address.Identifier.StartsWith("s=",StringComparison.Ordinal)?
        address.Identifier[2..]:throw new InvalidDataException("Unknown internal S7 address.");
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
        public Task<byte[]> ReadAsync(int offset,int count,CancellationToken ct)=>_client.ReadBytesAsync(S7.Net.DataType.DataBlock,_db,offset,count,ct);
        public Task WriteAsync(int offset,byte[] bytes,CancellationToken ct)=>_client.WriteBytesAsync(S7.Net.DataType.DataBlock,_db,offset,bytes,ct);
        public Task WriteBitAsync(int offset,int bit,bool value,CancellationToken ct)=>_client.WriteBitAsync(S7.Net.DataType.DataBlock,_db,offset,bit,value,ct);
        public void Abort()=>_client.Close();
        public void Dispose()=>((IDisposable)_client).Dispose();
    }
}
