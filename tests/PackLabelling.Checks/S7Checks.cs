using System.Buffers.Binary;
using PackLabelling.Contracts;
using PackLabelling.Core;
using PackLabelling.Infrastructure;

internal static class S7Checks {
    private static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    private static async Task Fails(Func<Task> action){try{await action();}catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or OperationCanceledException){return;}throw new Exception("Expected S7 failure.");}
    internal static PlcOptions Options()=>new(){Id="s7-app",Role=PlcRole.RollApplicator,Protocol="S7",EndpointUrl="s7://127.0.0.1:102",IoTimeoutMs=1000,S7=new(){DbNumber=100}};
    public static Task NativeWire() {
        foreach(string name in S7NativeCodec.Structures.Select(s=>s.Name)){var v=S7TestData.Default(name);var decoded=S7NativeCodec.Decode(name,S7NativeCodec.Encode(v));Check(v.Fields.All(x=>Equals(x.Value,decoded.Fields[x.Key])),"S7 native value changed field type/content.");}
        var cmd=S7TestData.Default("HMI_CMD").With(("ContractToken",0x01020304u),("CommandRevision",7u),("JobSequence",42u),("CommandCode",(byte)2),
            ("RequestSequence",9u),("RunEpoch",11u),("PcHeartbeat",13u),("ManualBlow",true),("ManualForward",true));
        Check(S7NativeCodec.Encode(cmd).SequenceEqual(Convert.FromHexString("01020304000000070000002A0200000000090000000B0000000D050000000000000000000000")),"S7 big endian, word alignment or packed BOOLs differ from the fixed reference vector.");
        Check(S7NativeCodec.Structures.Select(s=>s.Size).SequenceEqual([42,38,190,54])&&S7NativeCodec.Structures.Select(s=>s.Offset).SequenceEqual([28,70,108,298]),"Native DB layout changed without a new contract.");
        Check(S7NativeCodec.ExpectedHeader().AsSpan(0,4).SequenceEqual(Convert.FromHexString("504C5337")),"S7 native header endianness changed.");return Task.CompletedTask;
    }
    public static async Task MalformedNative() {
        var bad=S7NativeCodec.Encode(S7TestData.Default("HMI_STS"));var shape=S7NativeCodec.Shape("HMI_STS");int offset=shape.Fields.Single(f=>f.Name=="ProductCode").Offset;
        bad[offset]=0;bad[offset+1]=63;await Fails(()=>{S7NativeCodec.Decode("HMI_STS",bad);return Task.CompletedTask;});
        await Fails(()=>{S7NativeCodec.Decode("HMI_CMD",new byte[27]);return Task.CompletedTask;});
        await Fails(()=>{S7NativeCodec.Encode(S7TestData.Default("HMI_CMD").With(("JobSequence",1)));return Task.CompletedTask;});
    }
    public static async Task ReadOnlyAndCommands() {
        var bytes=new Memory();PlcDbSnapshot? db=null;
        await using var plc=new S7Transport(Options(),bytes,snapshotRead:(_,snapshot)=>db=snapshot);
        await plc.ConnectAsync(default);
        bytes.Reads.Clear();
        var frame=await plc.ReadAsync(default);
        Check(bytes.Reads.First()==(0,352)&&bytes.Reads.Count==2&&db?.Blocks.Count==4&&db.Blocks["HMI_STS"]["ProductCode"]=="Артикул-123",
            "S7 did not read the full DB body and expose all four blocks.");
        Check(frame.ProgramRunning&&frame.RunEpoch==7&&frame.ProductCode=="Артикул-123"&&bytes.Writes.Count==0&&bytes.BitWrites==0,"S7 initialization/read changed data or lost state.");
        Check(frame.FirmwareVersion is null,"An older S7 reply reported a firmware version.");
        bytes.Set(bytes.Value("HMI_DIAG").With(
            ("FirmwareVersionKnown",true),("FirmwareMajor",(byte)4),("FirmwareMinor",(byte)13)));
        frame=await plc.ReadAsync(default);
        Check(frame.FirmwareVersion==PlcFirmwareVersion.RequiredApplicator,"S7 did not report the expected applicator firmware.");
        bytes.Set(bytes.Value("HMI_DIAG").With(("FirmwareMinor",(byte)12)));
        Check((await plc.ReadAsync(default)).FirmwareVersion==new PlcFirmwareVersion(4,12),
            "S7 discarded a firmware version that differed from the expected one.");
        await plc.WriteAsync(new(PlcCommandCode.Apply,42,15,7),default);
        Check(bytes.Writes.Select(w=>w.Offset).SequenceEqual([74,70,74]),"S7 command did not use odd/root/even phases.");
        Check(BinaryPrimitives.ReadUInt32BigEndian(bytes.Writes[0].Bytes)==7&&S7NativeCodec.Decode("HMI_CMD",bytes.Writes[1].Bytes).Get<uint>("CommandRevision")==7&&
            BinaryPrimitives.ReadUInt32BigEndian(bytes.Writes[2].Bytes)==8,"S7 command payload carried an even revision.");
        var cmd=bytes.Value("HMI_CMD");Check(cmd.Get<uint>("JobSequence")==42&&cmd.Get<uint>("PcHeartbeat")==123&&cmd.Get<uint>("ContractToken")== (8u^0x504C0004u),"S7 command corrupted native fields/token.");
    }
    public static async Task WrongHeaderAndFailures() {
        var wrong=new Memory();wrong.Data[0]=0;await using(var plc=new S7Transport(Options(),wrong)){await Fails(()=>plc.ConnectAsync(default));Check(wrong.ReadCount==1&&wrong.Aborted&&wrong.Writes.Count==0,"Wrong DB/header was accepted or repaired automatically.");}
        foreach(int phase in new[]{1,2,3}) {
            var bytes=new Memory{FailWrite=phase};await using var plc=new S7Transport(Options(),bytes);await plc.ConnectAsync(default);
            await Fails(()=>plc.WriteAsync(new(PlcCommandCode.Apply,42,ExpectedRunEpoch:7),default));
            Check(bytes.Writes.Count==phase&&bytes.Aborted,"A failed native S7 write continued/retried.");
        }
    }
    public static async Task BlockedReadAborts() {
        var options=Options();options.IoTimeoutMs=100;var bytes=new Memory();await using var plc=new S7Transport(options,bytes);await plc.ConnectAsync(default);bytes.BlockRead=true;
        await Fails(()=>plc.ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(2)));Check(bytes.Aborted&&bytes.Writes.Count==0,"Blocked S7 I/O was not aborted.");
    }
    public static async Task ManualBitsAndWriteBoundary() {
        var bytes=new Memory();bytes.Set(S7TestData.Default("HMI_STS").With(("ServiceModeActive",true)));bytes.Set(S7TestData.Default("HMI_CMD").With(("ManualBlow",true),("ManualBack",true)));
        await using var plc=new S7Transport(Options(),bytes);await plc.ConnectAsync(default);await plc.SetServiceOutputAsync("Вакуум",true,default);
        Check(bytes.BitWrites==1&&bytes.Writes.Count==0&&bytes.Value("HMI_CMD").Get<bool>("ManualBlow")&&bytes.Value("HMI_CMD").Get<bool>("ManualBack")&&bytes.Value("HMI_CMD").Get<bool>("ManualVacuum"),"S7 manual service overwrote adjacent bits or replayed a command.");
        await Fails(()=>plc.SetServiceOutputAsync("HMI_STS.ProgramRunning",true,default));
        Check(bytes.BitWrites==1&&bytes.Writes.Count==0,"Native write escaped SET/CMD boundary.");
    }
    public static async Task LineCommandsAndSettings() {
        var options=Options();options.Role=PlcRole.RollLine;var bytes=new Memory();await using(var line=new S7Transport(options,bytes)) {
            await line.ConnectAsync(default);await line.WriteAsync(new(PlcCommandCode.Prepared,42,15,7),default);
            Check(bytes.Value("HMI_CMD").Get<byte>("CommandCode")==6,"S7 line completion/prepared contract was rejected.");
            await Fails(()=>line.SetServiceOutputAsync("Вакуум",true,default));
        }
        bytes=new Memory();await using var plc=new S7Transport(Options(),bytes);await plc.ConnectAsync(default);
        var settings=await plc.ReadLabellerSettingsAsync(default);uint committed=await plc.WriteLabellerSettingsAsync(settings.With(("BlowLead_ms",200)),2,7,default);
        Check(committed==4&&bytes.Value("HMI_SET").Get<int>("BlowLead_ms")==200&&bytes.Writes.Select(w=>w.Offset).SequenceEqual([28,28,28]),"Native S7 settings transaction failed.");
    }
    public static Task SavedSettingsAndValidation() {
        var options=Options();options.ValidateConnection();var all=new EquipmentOptions{Simulation=true,Plcs=[options]};
        EquipmentConnections.Apply(all,new(12,[new(NetworkDeviceKind.Plc,options.Id,"192.168.1.50",102)]));
        Check(new Uri(options.EndpointUrl).Scheme=="s7"&&new Uri(options.EndpointUrl).Host=="192.168.1.50"&&options.S7.DbNumber==100,"Saved SQL settings changed S7 protocol/DB or failed to apply IP.");
        return Task.CompletedTask;
    }
    public static async Task SecondAreaIsolation() {
        var options=Options();options.Role=PlcRole.PalletLine;options.S7.PalletSide2DbNumber=101;
        var memory=new Memory{SecondDb=new Memory()};memory.SecondDb.Set(memory.SecondDb.Value("HMI_STS").With(("UnitNumber",999u)));
        await using var plc=new S7Transport(options,memory);await plc.ConnectAsync(default);
        Check((await plc.ReadAreaAsync(1,default)).UnitNumber==999,"Second pallet area was read from the primary DB.");
        await plc.WriteAsync(new(PlcCommandCode.Complete,17,17,7,1),default);
        Check(memory.Writes.Count==0&&memory.SecondDb.Writes.Count==3&&memory.SecondDb.Value("HMI_CMD").Get<uint>("JobSequence")==17,"A side-2 completion changed side 1.");
    }
    internal sealed class Memory : IS7ByteAccess {
        public byte? CpuCode;
        public Task<byte?> ReadCpuStatusAsync(CancellationToken ct)=>Task.FromResult(CpuCode);
        public Memory? SecondDb;
        public byte[] Data {get;}=new byte[352];public bool Aborted,BlockRead;public int ReadCount,BitWrites,FailWrite;
        public Func<int,int,byte[]?>? ReadOverride;public Action? AfterWrite;
        public List<(int Offset,byte[] Bytes)> Writes {get;}=[];
        public List<(int Offset,int Count)> Reads {get;}=[];
        public Memory(){S7NativeCodec.ExpectedHeader().CopyTo(Data,0);foreach(string name in S7NativeCodec.Structures.Select(s=>s.Name))Set(S7TestData.Default(name));}
        public void Set(LabellerUdtValue value)=>S7NativeCodec.Encode(value).CopyTo(Data,S7NativeCodec.Shape(value.Name).Offset);
        public LabellerUdtValue Value(string name){var s=S7NativeCodec.Shape(name);return S7NativeCodec.Decode(name,Data.AsSpan(s.Offset,s.Size).ToArray());}
        public Task OpenAsync(CancellationToken ct)=>Task.CompletedTask;
        public Task<byte[]> ReadAsync(int offset,int count,CancellationToken ct){ct.ThrowIfCancellationRequested();ReadCount++;Reads.Add((offset,count));return BlockRead?new TaskCompletionSource<byte[]>().Task:Task.FromResult(ReadOverride?.Invoke(offset,count)??Data.AsSpan(offset,count).ToArray());}
        public Task WriteAsync(int offset,byte[] bytes,CancellationToken ct){ct.ThrowIfCancellationRequested();Writes.Add((offset,bytes.ToArray()));if(Writes.Count==FailWrite)throw new IOException("Injected partial S7 write.");bytes.CopyTo(Data,offset);AfterWrite?.Invoke();return Task.CompletedTask;}
        public Task WriteBitAsync(int offset,int bit,bool value,CancellationToken ct){ct.ThrowIfCancellationRequested();BitWrites++;Data[offset]=(byte)(value?Data[offset]|1<<bit:Data[offset]&~(1<<bit));return Task.CompletedTask;}
        public Task<byte[]> ReadDbAsync(int db,int offset,int count,CancellationToken ct)=>db==101&&SecondDb is not null?SecondDb.ReadAsync(offset,count,ct):throw new IOException("Unknown DB.");
        public Task WriteDbAsync(int db,int offset,byte[] bytes,CancellationToken ct)=>db==101&&SecondDb is not null?SecondDb.WriteAsync(offset,bytes,ct):throw new IOException("Unknown DB.");
        public void Abort()=>Aborted=true;public void Dispose(){}
    }
}

