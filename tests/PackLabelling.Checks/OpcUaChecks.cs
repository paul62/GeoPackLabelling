using Opc.Ua;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class OpcUaChecks {
    private static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
    private static async Task Fails(Func<Task> operation) {
        bool failed=false;
        try { await operation(); } catch(Exception ex) when(ex is IOException||ex is InvalidDataException) { failed=true; }
        Check(failed,"Expected OPC UA operation to fail.");
    }
    private static DataValue V(object value,uint quality=StatusCodes.Good)=>new(new Variant(value),new StatusCode(quality));
    private static DataValue[] Frame(uint sequence=12)=>[V(sequence),V(true),V(true),V(false),V(false),V(34827u),V(20u),V(19u),V(true),V(5u),V(1u),V("100241"),V(false),V(0u),V(0u),V((byte)0),V((ushort)0),V(true),V(false),V(false),V(false),V(false),V(3u)];
    public static async Task CycleFields() {
        foreach(var(index,bad) in new (int,object)[]{(11,100241),(12,1),(13,1),(14,1),(15,10u),(16,1u),(17,1),(18,1),(19,1),(20,1),(21,1),(22,3)}) {
            var fake=new Nodes();var frame=Frame();frame[index]=V(bad);fake.Reads.Enqueue([V(2u)]);fake.Reads.Enqueue(frame);
            await Fails(async()=>{await new OpcUaPlcProtocol(Options(),fake).ReadAsync(default);});
        }
        var old=new Nodes();var invalid=Frame();invalid[22]=V(2u);old.Reads.Enqueue([V(2u)]);old.Reads.Enqueue(invalid);
        await Fails(async()=>{await new OpcUaPlcProtocol(Options(),old).ReadAsync(default);});
    }
    private static OpcUaNodeAddress Address(string name)=>new(){NamespaceUri="urn:packlabelling:test",Identifier="s="+name};
    private static PlcOptions Options()=>new() {
        Id="opc-test",SnapshotAttempts=3,
        Nodes=new() {
            ReadRevision=Address("ReadRevision"),RequestSequence=Address("RequestSequence"),
            Request=Address("Request"),Ready=Address("Ready"),LabelReady=Address("LabelReady"),Fault=Address("Fault"),
            UnitNumber=Address("UnitNumber"),PrintedSequence=Address("PrintedSequence"),AppliedSequence=Address("AppliedSequence"),
            CommandRevision=Address("CommandRevision"),JobSequence=Address("JobSequence"),
            CommandCode=Address("CommandCode"),CommandRequestSequence=Address("CommandRequestSequence"),
            ProgramRunning=Address("ProgramRunning"),Heartbeat=Address("Heartbeat"),RunEpoch=Address("RunEpoch"),CommandRunEpoch=Address("CommandRunEpoch"),CommandContractToken=Address("CommandContractToken")
        }
    };
    public static Task NamespaceRemapping() {
        var first=new NamespaceTable();first.Append("urn:other");first.Append("urn:packlabelling:test");
        var second=new NamespaceTable();second.Append("urn:packlabelling:test");second.Append("urn:other");
        var a=OpcUaTransport.ResolveNode(Address("Ready"),first);
        var b=OpcUaTransport.ResolveNode(Address("Ready"),second);
        Check(a.NamespaceIndex!=b.NamespaceIndex&&Equals(a.Identifier,b.Identifier),"Node was tied to a namespace index.");
        bool failed=false;try{OpcUaTransport.ResolveNode(new(){NamespaceUri="urn:missing",Identifier="s=Ready"},first);}catch(IOException){failed=true;}
        Check(failed,"Missing namespace was silently created.");
        return Task.CompletedTask;
    }
    public static Task EndpointSecurity() {
        const string url="opc.tcp://localhost:4840";
        var insecure=new EndpointDescription{EndpointUrl=url,SecurityMode=MessageSecurityMode.None,SecurityPolicyUri=SecurityPolicies.None,SecurityLevel=255};
        var secure=new EndpointDescription{EndpointUrl=url,SecurityMode=MessageSecurityMode.SignAndEncrypt,SecurityPolicyUri=SecurityPolicies.Basic256Sha256,SecurityLevel=1};
        Check(ReferenceEquals(OpcUaTransport.SelectEndpoint([insecure,secure],url),secure),"Insecure endpoint selected.");
        bool failed=false;try{OpcUaTransport.SelectEndpoint([insecure],url);}catch(IOException){failed=true;}
        Check(failed,"Security silently downgraded.");
        return Task.CompletedTask;
    }
    public static async Task QualityAndTypes() {
        foreach(uint status in new[]{StatusCodes.BadNodeIdUnknown,StatusCodes.UncertainLastUsableValue}) {
            var fake=new Nodes();var frame=Frame();frame[2]=V(true,status);
            fake.Reads.Enqueue([V(2u)]);fake.Reads.Enqueue(frame);
            await Fails(async()=>{await new OpcUaPlcProtocol(Options(),fake).ReadAsync(default);});
        }
        var wrong=new Nodes();var invalid=Frame();invalid[5]=V(34827); // Int32 is not UDINT / UInt32.
        wrong.Reads.Enqueue([V(2u)]);wrong.Reads.Enqueue(invalid);
        await Fails(async()=>{await new OpcUaPlcProtocol(Options(),wrong).ReadAsync(default);});
    }
    public static async Task ConsistentSnapshot() {
        var fake=new Nodes();
        foreach(var response in new DataValue[][]{[V(2u)],Frame(11),[V(4u)],[V(4u)],Frame(12),[V(4u)]})fake.Reads.Enqueue(response);
        var frame=await new OpcUaPlcProtocol(Options(),fake).ReadAsync(default);
        Check(frame.RequestSequence==12&&fake.ReadCount==6,"A mixed status snapshot reached the service.");
    }
    public static async Task IncompleteSnapshot() {
        var fake=new Nodes();for(int i=0;i<3;i++)fake.Reads.Enqueue([V(3u)]);
        await Fails(async()=>{await new OpcUaPlcProtocol(Options(),fake).ReadAsync(default);});
        Check(fake.ReadCount==3&&fake.ReadSizes.All(s=>s==1),"An in-progress status was read as complete.");
    }
    public static async Task PartialWrite() {
        foreach(int phase in new[]{1,2}) {
            var fake=new Nodes{FailurePhase=phase,FailureStatus=StatusCodes.BadNotWritable};fake.Reads.Enqueue([V(6u)]);
            await Fails(()=>new OpcUaPlcProtocol(Options(),fake).WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:1),default));
            Check(fake.Writes.Count==phase,"A command was committed after a rejected write.");
            Check((uint)fake.Writes[0][0].Value==7u,"Preparation was not marked incomplete.");
        }
    }
    public static async Task AsynchronousWrite() {
        var fake=new Nodes{FailurePhase=2,FailureStatus=StatusCodes.GoodCompletesAsynchronously};fake.Reads.Enqueue([V(6u)]);
        await Fails(()=>new OpcUaPlcProtocol(Options(),fake).WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:1),default));
        Check(fake.Writes.Count==2,"An asynchronous payload was committed before completion.");
    }
    public static async Task RevisionRecovery() {
        foreach(var(old,preparing,committed) in new[]{(9u,11u,12u),(uint.MaxValue-1,uint.MaxValue,0u),(uint.MaxValue,1u,2u)}) {
            var fake=new Nodes();fake.Reads.Enqueue([V(old)]);
            await new OpcUaPlcProtocol(Options(),fake).WriteAsync(new(PlcCommandCode.Apply,42,15,7),default);
            Check(fake.Writes.Count==3&&(uint)fake.Writes[0][0].Value==preparing&&(uint)fake.Writes[2][0].Value==committed,"Revision recovery/wrap failed.");
            Check(fake.Writes[1][1].Value is byte code&&code==2&&fake.Writes[1][2].Value is uint request&&request==15,"Command types changed.");
            Check(fake.Writes[1].Length==5&&fake.Writes[1][3].Value is uint epoch&&epoch==7,"The command lost its RUN epoch.");
            Check(fake.Writes[1][4].Value is uint token&&token==(committed^0x504C0003u),"The command lacks a revision-bound v3 token.");
        }
    }
    public static async Task HealthQualityAndTypes() {
        foreach(int index in new[]{8,9,10}) {
            foreach(uint quality in new[]{StatusCodes.BadNodeIdUnknown,StatusCodes.UncertainLastUsableValue}) {
                var fake=new Nodes();var frame=Frame();frame[index].StatusCode=new StatusCode(quality);
                fake.Reads.Enqueue([V(2u)]);fake.Reads.Enqueue(frame);
                await Fails(async()=>{await new OpcUaPlcProtocol(Options(),fake).ReadAsync(default);});
            }
            var wrong=new Nodes();var invalid=Frame();invalid[index]=index==8?V(1u):V(1);
            wrong.Reads.Enqueue([V(2u)]);wrong.Reads.Enqueue(invalid);
            await Fails(async()=>{await new OpcUaPlcProtocol(Options(),wrong).ReadAsync(default);});
        }
    }
    public static async Task ServiceIoReadback() {
        var options=Options();
        options.ServiceIo=new PlcServiceIoOptions{
            ServiceModeNode=Address("ServiceModeActive"),
            Inputs=[new PlcServiceInput{Name="LabelSensor",Node=Address("ServiceInput1")}],
            Outputs=[new PlcServiceOutput{Name="Vacuum",ReadbackNode=Address("VacuumReadback"),CommandNode=Address("VacuumServiceCommand")}]
        };
        options.ServiceIo.Validate(options.Id,options.Nodes.All().Select(x=>x.Node).ToHashSet());
        var fake=new Nodes();
        fake.Reads.Enqueue([V(2u)]);fake.Reads.Enqueue(Frame());fake.Reads.Enqueue([V(2u)]);
        fake.Reads.Enqueue([V(true),V(true),V(false)]);
        var protocol=new OpcUaPlcProtocol(options,fake);
        var frame=await protocol.ReadAsync(default);
        Check(frame.ServiceModeActive&&frame.ServiceInputs is [{Name:"LabelSensor",Active:true}] &&
            frame.ServiceOutputs is [{Name:"Vacuum",Active:false}],"Service I/O did not show PLC readback.");
        Check(fake.ReadSizes.SequenceEqual([1,23,1,3]),"Service I/O read sequence differs.");
        await protocol.SetServiceOutputAsync("Vacuum",true,default);
        Check(fake.Writes.Count==1&&fake.Writes[0].Length==1&&fake.Writes[0][0].Node==Address("VacuumServiceCommand")&&
            fake.Writes[0][0].Value is bool active&&active,"Service output must write only the dedicated command node.");
        var invalid=new Nodes();invalid.Reads.Enqueue([V(2u)]);invalid.Reads.Enqueue(Frame());invalid.Reads.Enqueue([V(2u)]);
        invalid.Reads.Enqueue([V(true),V(1),V(false)]);
        await Fails(()=>new OpcUaPlcProtocol(options,invalid).ReadAsync(default));
        bool rejected=false;
        options.ServiceIo.Outputs[0].CommandNode=Address("CommandCode");
        try{options.ServiceIo.Validate(options.Id,options.Nodes.All().Select(x=>x.Node).ToHashSet());}
        catch(ArgumentException){rejected=true;}
        Check(rejected,"Service output was allowed to overwrite a production command node.");
    }
    public static async Task MissingEpoch() {
        var fake=new Nodes();bool failed=false;
        try{await new OpcUaPlcProtocol(Options(),fake).WriteAsync(new(PlcCommandCode.Reset,1),default);}
        catch(ArgumentException){failed=true;}
        Check(failed&&fake.ReadCount==0&&fake.Writes.Count==0,"A command without an epoch reached the PLC.");
    }
    private sealed class Nodes : IOpcUaNodeAccess {
        public readonly Queue<DataValue[]> Reads=new();
        public readonly List<int> ReadSizes=[];
        public readonly List<OpcUaWrite[]> Writes=[];
        public int ReadCount,FailurePhase;
        public uint FailureStatus;
        public Task<DataValue[]> ReadAsync(IReadOnlyList<OpcUaNodeAddress> nodes,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();ReadCount++;ReadSizes.Add(nodes.Count);
            return Task.FromResult(Reads.Dequeue());
        }
        public Task<StatusCode[]> WriteAsync(IReadOnlyList<OpcUaWrite> values,CancellationToken ct) {
            ct.ThrowIfCancellationRequested();Writes.Add(values.ToArray());
            var result=Enumerable.Repeat(new StatusCode(StatusCodes.Good),values.Count).ToArray();
            if(Writes.Count==FailurePhase)result[^1]=new(FailureStatus);
            return Task.FromResult(result);
        }
    }
}

