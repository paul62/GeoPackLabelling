using System.Text.Json;
using Opc.Ua;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class StructuredUdtChecks {
    private static void Check(bool condition,string message) {if(!condition)throw new Exception(message);}
    private static async Task Fails(Func<Task> action) {
        try {await action();}catch(Exception ex) when(ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException) {return;}
        throw new Exception("Expected UDT operation to be rejected.");
    }
    private static DataValue V(object value,uint quality=StatusCodes.Good)=>new(new Variant(value),new StatusCode(quality));
    private static OpcUaNodeAddress A(string name)=>new(){NamespaceUri=LabellerUdtCodec.ModelNamespaceUri,Identifier="s="+name};
    private static PlcOptions Options()=>new(){Id="udt-test",Role=PlcRole.RollApplicator,ExchangeMode="StructuredUdt",EndpointUrl="opc.tcp://127.0.0.1:4840",Authentication="Anonymous",
        StructuredNodes=new(){HmiSet=A("HMI_SET"),HmiCmd=A("HMI_CMD"),HmiSts=A("HMI_STS"),HmiDiag=A("HMI_DIAG"),
            SetRevision=A("HMI_SET.SetRevision"),CommandRevision=A("HMI_CMD.CommandRevision"),
            StatusReadRevision=A("HMI_STS.ReadRevision"),DiagReadRevision=A("HMI_DIAG.ReadRevision")}};
    private static JsonDocument Contract() {
        using var stream=typeof(LabellerUdtCodec).Assembly.GetManifestResourceStream("PackLabelling.LabellerUdtContract.json")!;
        return JsonDocument.Parse(stream);
    }
    internal static LabellerUdtValue Default(string name) {
        using var contract=Contract();var structure=contract.RootElement.GetProperty("Structures").EnumerateArray().Single(s=>s.GetProperty("Name").GetString()==name);
        var fields=structure.GetProperty("Fields").EnumerateArray().ToDictionary(f=>f.GetProperty("Name").GetString()!,f=>(object)(f.GetProperty("UaType").GetString() switch {
            "Boolean"=>(object)false,"Byte"=>(byte)0,"UInt16"=>(ushort)0,"Int32"=>0,"UInt32"=>0u,"String"=>"",_=>throw new Exception()
        }));
        var value=new LabellerUdtValue(name,fields);
        return name switch {
            "HMI_STS"=>value.With(("ContractVersion",3u),("ReadRevision",2u),("ProgramRunning",true),("Heartbeat",8u),("RunEpoch",7u),
                ("ProductCode","Артикул-123"),("HomePosition",true),("Ready",true)),
            "HMI_DIAG"=>value.With(("InterfaceVersion",3u),("ReadRevision",2u),("SettingsValid",true)),
            "HMI_CMD"=>value.With(("CommandRevision",6u),("PcHeartbeat",123u)),
            "HMI_SET"=>value.With(("SetRevision",2u),("BlowLead_ms",100),("PrintTimeout_ms",15000),("LabelArrivalTimeout_ms",1000),
                ("AwaitApplyTimeout_ms",120000),("ForwardTimeout_ms",5000),("ReturnTimeout_ms",5000),("LabelReleaseDelay_ms",300),
                ("ManualMaxOn_ms",1000),("PcWatchdogTimeout_ms",3000)),_=>value
        };
    }
    private static (NamespaceTable Namespaces,LabellerUdtCodec Codec) Model(bool remap=false) {
        var namespaces=new NamespaceTable();if(remap)namespaces.Append("urn:unrelated");namespaces.Append(LabellerUdtCodec.ModelNamespaceUri);
        ushort index=(ushort)namespaces.GetIndex(LabellerUdtCodec.ModelNamespaceUri);
        return(namespaces,new(namespaces,LabellerUdtCodec.Names.Select((name,i)=>new LabellerUdtBinding(name,new NodeId((uint)(1001+i),index),new NodeId((uint)(1501+i),index)))));
    }
    private static void State(Nodes fake,LabellerUdtCodec codec,LabellerUdtValue? sts=null,LabellerUdtValue? diag=null,uint after=2) {
        fake.Reads.Enqueue([V(2u),V(2u)]);fake.Reads.Enqueue([V(codec.Encode(sts??Default("HMI_STS"))),V(codec.Encode(diag??Default("HMI_DIAG")))]);
        fake.Reads.Enqueue([V(after),V(after)]);
    }
    private static void Writable(Nodes fake,LabellerUdtCodec codec,LabellerUdtValue value,string revision) {
        uint r=value.Get<uint>(revision);fake.Reads.Enqueue([V(r)]);fake.Reads.Enqueue([V(codec.Encode(value))]);fake.Reads.Enqueue([V(r)]);
    }
    public static Task WireCodec() {
        var(_,codec)=Model();
        foreach(string name in LabellerUdtCodec.Names) {
            var input=Default(name);var output=codec.Decode(name,V(codec.Encode(input)));
            Check(input.Fields.Count==output.Fields.Count&&input.Fields.All(f=>Equals(f.Value,output.Fields[f.Key])),"UDT round-trip lost a field/type.");
        }
        // Independent fixed UA binary vector: UInt32 little endian, Byte and four individual Boolean bytes.
        var command=Default("HMI_CMD").With(("ContractToken",0x01020304u),("CommandRevision",7u),("JobSequence",42u),("CommandCode",(byte)2),
            ("RequestSequence",9u),("RunEpoch",11u),("PcHeartbeat",13u),("ManualBlow",true),("ManualForward",true));
        byte[] expected=Convert.FromHexString("04030201070000002A00000002090000000B0000000D00000001000100");
        Check(((byte[])codec.Encode(command).Body).SequenceEqual(expected),"UDT encoding differs from the independent UA binary vector.");
        return Task.CompletedTask;
    }
    public static async Task InvalidPayloads() {
        var(_,codec)=Model();var encoded=codec.Encode(Default("HMI_CMD"));var bytes=(byte[])encoded.Body;
        foreach(var bad in new DataValue[]{V(encoded,StatusCodes.UncertainLastUsableValue),V(encoded,StatusCodes.BadDecodingError),V(bytes),
            V(new ExtensionObject(new ExpandedNodeId(new NodeId(999u,1)),bytes)),
            V(new ExtensionObject(encoded.TypeId,bytes[..^1])),V(new ExtensionObject(encoded.TypeId,bytes.Concat(new byte[]{0}).ToArray())),
            V(new ExtensionObject(encoded.TypeId,bytes[..^1].Concat(new byte[]{2}).ToArray()))})
            await Fails(()=>{codec.Decode("HMI_CMD",bad);return Task.CompletedTask;});
        await Fails(()=>{codec.Encode(Default("HMI_CMD").With(("PcHeartbeat",123)));return Task.CompletedTask;});
        await Fails(()=>{codec.Encode(Default("HMI_STS").With(("ProductCode",new string('x',65))));return Task.CompletedTask;});
    }
    public static async Task DefinitionValidation() {
        using var contract=Contract();var(namespaces,_)=Model();
        foreach(var structure in contract.RootElement.GetProperty("Structures").EnumerateArray()) {
            string name=structure.GetProperty("Name").GetString()!;
            StructureDefinition Definition()=>new(){BaseDataType=DataTypeIds.Structure,StructureType=StructureType.Structure,DefaultEncodingId=new NodeId(1501u,1),
                Fields=new StructureFieldCollection(structure.GetProperty("Fields").EnumerateArray().Select(f=>new StructureField{
                    Name=f.GetProperty("Name").GetString(),ValueRank=-1,DataType=f.GetProperty("UaType").GetString() switch {
                        "Boolean"=>DataTypeIds.Boolean,"Byte"=>DataTypeIds.Byte,"UInt16"=>DataTypeIds.UInt16,"Int32"=>DataTypeIds.Int32,
                        "UInt32"=>DataTypeIds.UInt32,"String"=>DataTypeIds.String,_=>throw new Exception()
                    }}))};
            void Validate(StructureDefinition d,byte access=0)=>LabellerUdtCodec.ValidateDefinition(name,new NodeId(1001u,1),
                new QualifiedName(structure.GetProperty("PlcType").GetString(),1),d,namespaces,-1,
                access==0?(byte)(name is "HMI_SET" or "HMI_CMD"?3:1):access,access==0?(byte)(name is "HMI_SET" or "HMI_CMD"?3:1):access);
            Validate(Definition());
            foreach(Action<StructureDefinition> mutate in new Action<StructureDefinition>[] {
                d=>d.Fields[0].DataType=DataTypeIds.Int32,d=>d.Fields[0].Name="DifferentField",d=>d.Fields[0].ValueRank=1,
                d=>d.Fields[0].IsOptional=true,d=>d.DefaultEncodingId=NodeId.Null,d=>d.BaseDataType=DataTypeIds.Union,
                d=>d.Fields.RemoveAt(d.Fields.Count-1),d=>(d.Fields[0],d.Fields[1])=(d.Fields[1],d.Fields[0])}) {
                var bad=Definition();mutate(bad);await Fails(()=>{Validate(bad);return Task.CompletedTask;});
            }
            if(name is "HMI_STS" or "HMI_DIAG")await Fails(()=>{Validate(Definition(),3);return Task.CompletedTask;});
        }
    }
    public static async Task NamespaceRemapping() {
        var(_,first)=Model();var(_,second)=Model(true);var value=Default("HMI_STS");
        await Fails(()=>{second.Decode("HMI_STS",V(first.Encode(value)));return Task.CompletedTask;});
        Check(second.Decode("HMI_STS",V(second.Encode(value))).Get<string>("ProductCode")=="Артикул-123","Reconnect namespace remapping failed.");
    }
    public static async Task ConsistentSnapshot() {
        var(_,codec)=Model();var fake=new Nodes();
        State(fake,codec,Default("HMI_STS").With(("Heartbeat",4u)),after:4);State(fake,codec);
        var frame=await new OpcUaStructuredProtocol(Options(),fake,codec).ReadAsync(default);
        Check(frame.ProgramRunning&&frame.Heartbeat==8&&frame.RunEpoch==7&&frame.ProductCode=="Артикул-123"&&fake.ReadCount==6&&fake.Writes.Count==0,"Mixed UDT snapshot escaped.");
    }
    public static async Task InvalidSnapshots() {
        var(_,codec)=Model();
        foreach(bool odd in new[]{true,false}) {
            var fake=new Nodes();for(int i=0;i<3;i++) {
                if(odd)fake.Reads.Enqueue([V(3u),V(3u)]);
                else State(fake,codec,diag:Default("HMI_DIAG").With(("ReadRevision",4u)));
            }
            await Fails(()=>new OpcUaStructuredProtocol(Options(),fake,codec).ReadAsync(default));Check(fake.Writes.Count==0,"Read changed PLC.");
        }
        foreach(var bad in new[]{Default("HMI_STS").With(("ContractVersion",2u)),Default("HMI_STS").With(("CycleState",(byte)99))}) {
            var fake=new Nodes();State(fake,codec,bad);await Fails(()=>new OpcUaStructuredProtocol(Options(),fake,codec).ReadAsync(default));
        }
    }
    public static async Task CommandCommitAndPreservation() {
        var(_,codec)=Model();
        foreach(var(old,odd,even) in new[]{(6u,7u,8u),(9u,11u,12u),(uint.MaxValue-1,uint.MaxValue,0u),(uint.MaxValue,1u,2u)}) {
            var fake=new Nodes();Writable(fake,codec,Default("HMI_CMD").With(("CommandRevision",old),("ManualVacuum",true)),"CommandRevision");
            await new OpcUaStructuredProtocol(Options(),fake,codec).WriteAsync(new(PlcCommandCode.Apply,42,15,7),default);
            Check(fake.Writes.Count==3&&fake.Writes.All(x=>x.Length==1)&&(uint)fake.Writes[0][0].Value==odd&&(uint)fake.Writes[2][0].Value==even,"UDT commit phases incorrect.");
            var payload=codec.Decode("HMI_CMD",V(fake.Writes[1][0].Value));
            Check(payload.Get<uint>("CommandRevision")==odd&&payload.Get<uint>("ContractToken")== (even^0x504C0003u)&&payload.Get<uint>("RunEpoch")==7&&
                payload.Get<uint>("JobSequence")==42&&payload.Get<uint>("RequestSequence")==15&&payload.Get<byte>("CommandCode")==2&&
                payload.Get<uint>("PcHeartbeat")==123&&payload.Get<bool>("ManualVacuum"),"Whole UDT write corrupted untouched fields/token.");
        }
    }
    public static async Task FailedPhases() {
        var(_,codec)=Model();
        foreach(int phase in new[]{1,2,3})foreach(uint status in new[]{StatusCodes.BadNotWritable,StatusCodes.GoodCompletesAsynchronously}) {
            var fake=new Nodes{FailurePhase=phase,FailureStatus=status};Writable(fake,codec,Default("HMI_CMD"),"CommandRevision");
            await Fails(()=>new OpcUaStructuredProtocol(Options(),fake,codec).WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),default));
            Check(fake.Writes.Count==phase,"UDT failure caused a later commit or retry.");
        }
        using var cancelled=new CancellationTokenSource();var stopped=new Nodes{CancelAfterWrite=cancelled};Writable(stopped,codec,Default("HMI_CMD"),"CommandRevision");
        try {await new OpcUaStructuredProtocol(Options(),stopped,codec).WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),cancelled.Token);throw new Exception("Expected cancellation.");}
        catch(OperationCanceledException) {Check(stopped.Writes.Count==1,"Cancelled write reached commit.");}
    }
    public static async Task InvalidCommands() {
        var(_,codec)=Model();var fake=new Nodes();var protocol=new OpcUaStructuredProtocol(Options(),fake,codec);
        foreach(var command in new PlcCommand[]{new(PlcCommandCode.Apply,1),new(PlcCommandCode.Apply,0,ExpectedRunEpoch:7),new(PlcCommandCode.Complete,1,ExpectedRunEpoch:7)})
            await Fails(()=>protocol.WriteAsync(command,default));
        Check(fake.ReadCount==0&&fake.Writes.Count==0,"Invalid UDT command reached PLC.");
    }
    public static async Task TransactionSerialization() {
        var(_,codec)=Model();var fake=new Nodes{BlockPhase=2};
        Writable(fake,codec,Default("HMI_CMD"),"CommandRevision");
        Writable(fake,codec,Default("HMI_CMD").With(("CommandRevision",8u)),"CommandRevision");
        var protocol=new OpcUaStructuredProtocol(Options(),fake,codec);
        var first=protocol.WriteAsync(new(PlcCommandCode.Apply,11,ExpectedRunEpoch:7),default);
        await fake.PhaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second=protocol.WriteAsync(new(PlcCommandCode.Apply,22,ExpectedRunEpoch:7),default);
        Check(fake.ReadCount==3&&fake.Writes.Count==2,"Concurrent UDT commands interleaved during a transaction.");
        fake.ReleasePhase.SetResult();await Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(2));
        Check(fake.Writes.Count==6&&codec.Decode("HMI_CMD",V(fake.Writes[1][0].Value)).Get<uint>("JobSequence")==11&&
            codec.Decode("HMI_CMD",V(fake.Writes[4][0].Value)).Get<uint>("JobSequence")==22,"Serialized UDT command payloads mixed.");
    }
    public static async Task SettingsTransactionAndGuards() {
        var(_,codec)=Model();var settings=Default("HMI_SET");
        var fake=new Nodes();State(fake,codec);Writable(fake,codec,Default("HMI_CMD"),"CommandRevision");Writable(fake,codec,settings,"SetRevision");
        uint revision=await new OpcUaStructuredProtocol(Options(),fake,codec).WriteSettingsAsync(settings.With(("BlowLead_ms",200)),2,7,default);
        var payload=codec.Decode("HMI_SET",V(fake.Writes[1][0].Value));
        Check(revision==4&&payload.Get<uint>("SetRevision")==3&&payload.Get<int>("BlowLead_ms")==200&&(uint)fake.Writes[2][0].Value==4,"SET transaction failed.");
        foreach(var status in new[]{Default("HMI_STS").With(("RunEpoch",8u)),Default("HMI_STS").With(("Busy",true)),Default("HMI_STS").With(("ForwardActive",true))}) {
            var bad=new Nodes();State(bad,codec,status);await Fails(()=>new OpcUaStructuredProtocol(Options(),bad,codec).WriteSettingsAsync(settings,2,7,default));
            Check(bad.Writes.Count==0,"SET was written while unsafe.");
        }
        var stale=new Nodes();State(stale,codec);Writable(stale,codec,Default("HMI_CMD"),"CommandRevision");Writable(stale,codec,settings.With(("SetRevision",4u)),"SetRevision");
        await Fails(()=>new OpcUaStructuredProtocol(Options(),stale,codec).WriteSettingsAsync(settings,2,7,default));Check(stale.Writes.Count==0,"Stale SET overwrote PLC.");
        var invalid=new Nodes();await Fails(()=>new OpcUaStructuredProtocol(Options(),invalid,codec).WriteSettingsAsync(settings.With(("PcWatchdogEnabled",true)),2,7,default));
        Check(invalid.ReadCount==0&&invalid.Writes.Count==0,"Unsupported PC watchdog was enabled.");
        foreach(int phase in new[]{1,2,3}) {
            var partial=new Nodes{FailurePhase=phase,FailureStatus=StatusCodes.BadNotWritable};
            State(partial,codec);Writable(partial,codec,Default("HMI_CMD"),"CommandRevision");Writable(partial,codec,settings,"SetRevision");
            await Fails(()=>new OpcUaStructuredProtocol(Options(),partial,codec).WriteSettingsAsync(settings,2,7,default));
            Check(partial.Writes.Count==phase,"A failed SET phase continued to a later commit.");
        }
    }
    public static async Task InitialReadsAndService() {
        var(_,codec)=Model();var fake=new Nodes();Writable(fake,codec,Default("HMI_SET"),"SetRevision");Writable(fake,codec,Default("HMI_CMD"),"CommandRevision");State(fake,codec);
        var options=Options();options.ServiceIo=new(){ServiceModeNode=A("ServiceMode"),Outputs=[new(){Name="Vacuum",ReadbackNode=A("VacuumActive"),CommandNode=A("ManualVacuum")} ]};
        var protocol=new OpcUaStructuredProtocol(options,fake,codec);await protocol.ValidateInitialValuesAsync(default);
        Check(fake.ReadCount==9&&fake.Writes.Count==0,"Initial UDT check wrote a command/settings.");
        await protocol.SetServiceOutputAsync("Vacuum",false,default);
        Check(fake.Writes.Count==1&&fake.Writes[0][0].Node==A("ManualVacuum")&&Equals(fake.Writes[0][0].Value,false),"Manual service replayed an old production UDT command.");
    }
    public static async Task Configuration() {
        var options=Options();options.ValidateOpcUa();Check(options.CycleNodes().Count()==8,"UDT config still requires thirty scalar fields.");
        options.Role=PlcRole.RollLine;await Fails(()=>{options.ValidateOpcUa();return Task.CompletedTask;});
        options.Role=PlcRole.RollApplicator;options.StructuredNodes.CommandRevision=options.StructuredNodes.HmiCmd;
        await Fails(()=>{options.ValidateOpcUa();return Task.CompletedTask;});
        Check(new PlcOptions().ExchangeMode=="Scalar","Existing configurations silently changed modes.");
    }
    private sealed class Nodes : IOpcUaNodeAccess {
        public Queue<DataValue[]> Reads {get;}=new();
        public List<OpcUaWrite[]> Writes {get;}=[];
        public int ReadCount,FailurePhase;
        public uint FailureStatus;
        public CancellationTokenSource? CancelAfterWrite;
        public int BlockPhase;
        public TaskCompletionSource PhaseEntered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePhase {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DataValue[]> ReadAsync(IReadOnlyList<OpcUaNodeAddress> nodes,CancellationToken ct) {ct.ThrowIfCancellationRequested();ReadCount++;return Task.FromResult(Reads.Dequeue());}
        public async Task<StatusCode[]> WriteAsync(IReadOnlyList<OpcUaWrite> values,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();Writes.Add(values.ToArray());CancelAfterWrite?.Cancel();
            if(Writes.Count==BlockPhase) {PhaseEntered.SetResult();await ReleasePhase.Task.WaitAsync(ct);}
            return Enumerable.Repeat(new StatusCode(Writes.Count==FailurePhase?FailureStatus:StatusCodes.Good),values.Count).ToArray();
        }
    }
}
