using Opc.Ua;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed record OpcUaWrite(OpcUaNodeAddress Node,object Value);

// The seam permits fault injection without an OPC UA server. Values retain their UA quality/type.
public interface IOpcUaNodeAccess {
    Task<DataValue[]> ReadAsync(IReadOnlyList<OpcUaNodeAddress> nodes,CancellationToken ct);
    Task<StatusCode[]> WriteAsync(IReadOnlyList<OpcUaWrite> values,CancellationToken ct);
}

public sealed class OpcUaPlcProtocol(PlcOptions options,IOpcUaNodeAccess access) {
    private readonly OpcUaNodes _nodes=options.Nodes;

    public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
        for(int attempt=0;attempt<options.SnapshotAttempts;attempt++) {
            uint before=await ReadUInt32Async(_nodes.ReadRevision,ct);
            if((before&1)==0) {
                OpcUaNodeAddress[] fields=[_nodes.RequestSequence,_nodes.Request,_nodes.Ready,_nodes.LabelReady,
                    _nodes.Fault,_nodes.UnitNumber,_nodes.PrintedSequence,_nodes.AppliedSequence,
                    _nodes.ProgramRunning,_nodes.Heartbeat,_nodes.RunEpoch,
                    _nodes.ProductCode,_nodes.ApplyRequest,_nodes.ApplyRequestSequence,_nodes.PrintPermitSequence,
                    _nodes.CycleState,_nodes.FaultCode,_nodes.HomePosition,_nodes.PadContact,_nodes.LowerPosition,
                    _nodes.PrintFinished,_nodes.LabelPresent,_nodes.ContractVersion];
                var values=await access.ReadAsync(fields,ct);
                if(values.Length!=fields.Length)throw new IOException("OPC UA status response length mismatch.");
                var frame=new PlcFrame(Value<uint>(values[0],"RequestSequence"),Value<bool>(values[1],"Request"),
                    Value<bool>(values[2],"Ready"),Value<bool>(values[3],"LabelReady"),Value<bool>(values[4],"Fault"),
                    Value<uint>(values[5],"UnitNumber"),Value<uint>(values[6],"PrintedSequence"),Value<uint>(values[7],"AppliedSequence"),
                    Value<bool>(values[8],"ProgramRunning"),Value<uint>(values[9],"Heartbeat"),Value<uint>(values[10],"RunEpoch"),
                    Value<string>(values[11],"ProductCode"),Value<bool>(values[12],"ApplyRequest"),Value<uint>(values[13],"ApplyRequestSequence"),
                    Value<uint>(values[14],"PrintPermitSequence"),(ApplicatorStep)Value<byte>(values[15],"CycleState"),
                    (ApplicatorFault)Value<ushort>(values[16],"FaultCode"),Value<bool>(values[17],"HomePosition"),
                    Value<bool>(values[18],"PadContact"),Value<bool>(values[19],"LowerPosition"),Value<bool>(values[20],"PrintFinished"),
                    Value<bool>(values[21],"LabelPresent"),Value<uint>(values[22],"ContractVersion"));
                if(frame.ContractVersion!=3||frame.ProductCode.Length>64||!Enum.IsDefined(frame.Cycle))throw new InvalidDataException("Требуется PLC-контракт версии 3 и корректные поля цикла.");
                uint after=await ReadUInt32Async(_nodes.ReadRevision,ct);
                if(before==after&&(after&1)==0)return await ReadServiceIoAsync(frame,ct);
            }
            if(attempt+1<options.SnapshotAttempts)await Task.Delay(10,ct);
        }
        throw new IOException("OPC UA status changed during reading or ReadRevision stayed odd.");
    }

    internal async Task<PlcFrame> ReadServiceIoAsync(PlcFrame frame,CancellationToken ct) {
        var io=options.ServiceIo;
        if(io.ServiceModeNode is null&&io.Inputs.Count==0&&io.Outputs.Count==0)return frame;
        var addresses=new List<OpcUaNodeAddress>();
        if(io.ServiceModeNode is not null)addresses.Add(io.ServiceModeNode);
        addresses.AddRange(io.Inputs.Select(x=>x.Node));
        addresses.AddRange(io.Outputs.Select(x=>x.ReadbackNode));
        var values=await access.ReadAsync(addresses,ct);
        if(values.Length!=addresses.Count)throw new IOException("OPC UA сервис: число состояний не совпадает.");
        int offset=0;
        bool service=io.ServiceModeNode is not null&&Value<bool>(values[offset++],"ServiceMode");
        var inputs=io.Inputs.Select(x=>new DiscreteSignal(x.Name,Value<bool>(values[offset++],x.Name))).ToArray();
        var outputs=io.Outputs.Select(x=>new DiscreteSignal(x.Name,Value<bool>(values[offset++],x.Name))).ToArray();
        return frame with{ServiceModeActive=service,ServiceInputs=inputs,ServiceOutputs=outputs};
    }
    public Task SetServiceOutputAsync(string name,bool active,CancellationToken ct) {
        var target=options.ServiceIo.Outputs.SingleOrDefault(x=>x.Name==name)
            ??throw new InvalidOperationException("Неконфигурируемый выход: "+name);
        return WriteCheckedAsync([new(target.CommandNode,active)],ct);
    }
    public async Task WriteAsync(PlcCommand command,CancellationToken ct) {
        if(!Enum.IsDefined(command.Code))throw new ArgumentException("Unknown PLC command.");
        if(command.ExpectedRunEpoch==0)throw new ArgumentException("A PLC command requires the confirmed nonzero RunEpoch.");
        uint previous=await ReadUInt32Async(_nodes.CommandRevision,ct);
        uint baseline=unchecked(previous+(previous&1));
        uint preparing=unchecked(baseline+1),committed=unchecked(baseline+2);
        // Each phase is a separate completed UA operation. Never commit after a bad/partial write.
        await WriteCheckedAsync([new(_nodes.CommandRevision,preparing)],ct);
        await WriteCheckedAsync([new(_nodes.JobSequence,command.JobSequence),new(_nodes.CommandCode,(byte)command.Code),
            new(_nodes.CommandRequestSequence,command.RequestSequence),new(_nodes.CommandRunEpoch,command.ExpectedRunEpoch),
            new(_nodes.CommandContractToken,committed^0x504C0003u)],ct);
        await WriteCheckedAsync([new(_nodes.CommandRevision,committed)],ct);
    }

    private async Task<uint> ReadUInt32Async(OpcUaNodeAddress node,CancellationToken ct) {
        var result=await access.ReadAsync([node],ct);
        if(result.Length!=1)throw new IOException("OPC UA revision response length mismatch.");
        return Value<uint>(result[0],node.Identifier);
    }

    private async Task WriteCheckedAsync(OpcUaWrite[] values,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        var result=await access.WriteAsync(values,ct);
        if(result.Length!=values.Length)throw new IOException("OPC UA write response length mismatch.");
        for(int i=0;i<result.Length;i++)
            if(result[i]!=StatusCodes.Good)throw new IOException($"OPC UA write {values[i].Node.Identifier}: {result[i]} (synchronous Good required).");
    }

    private static T Value<T>(DataValue value,string name) {
        if(!StatusCode.IsGood(value.StatusCode))throw new IOException($"OPC UA read {name}: {value.StatusCode}.");
        if(value.Value is not T typed)throw new InvalidDataException($"OPC UA {name}: expected {typeof(T).Name}, received {value.Value?.GetType().Name??"null"}.");
        return typed;
    }
}

