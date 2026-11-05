using Opc.Ua;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

public sealed class OpcUaStructuredProtocol(PlcOptions options,IOpcUaNodeAccess access,LabellerUdtCodec codec) {
    private readonly LabellerUdtNodes _nodes=options.StructuredNodes;
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly OpcUaPlcProtocol _serviceIo=new(options,access);
    public async Task ValidateInitialValuesAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {
            // Validate all four wire bodies without executing or clearing anything.
            await ReadWritableAsync("HMI_SET",_nodes.HmiSet,_nodes.SetRevision,true,ct);
            await ReadWritableAsync("HMI_CMD",_nodes.HmiCmd,_nodes.CommandRevision,true,ct);
            await ReadStateAsync(ct);
        } finally {_gate.Release();}
    }
    public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {return await _serviceIo.ReadServiceIoAsync(ToFrame((await ReadStateAsync(ct)).Status),ct);}
        finally {_gate.Release();}
    }
    public async Task<LabellerUdtValue> ReadDiagnosticsAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {return (await ReadStateAsync(ct)).Diagnostics;}finally {_gate.Release();}
    }
    public async Task<LabellerUdtValue> ReadSettingsAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {return await ReadWritableAsync("HMI_SET",_nodes.HmiSet,_nodes.SetRevision,false,ct);}finally {_gate.Release();}
    }
    private async Task<(LabellerUdtValue Status,LabellerUdtValue Diagnostics)> ReadStateAsync(CancellationToken ct) {
        for(int attempt=0;attempt<options.SnapshotAttempts;attempt++) {
            var before=await RevisionsAsync([_nodes.StatusReadRevision,_nodes.DiagReadRevision],ct);
            if(before[0]==before[1]&&(before[0]&1)==0) {
                var values=await access.ReadAsync([_nodes.HmiSts,_nodes.HmiDiag],ct);
                if(values.Length!=2)throw new IOException("UDT status response length mismatch.");
                var status=codec.Decode("HMI_STS",values[0]);var diagnostics=codec.Decode("HMI_DIAG",values[1]);
                var after=await RevisionsAsync([_nodes.StatusReadRevision,_nodes.DiagReadRevision],ct);
                if(before.SequenceEqual(after)&&status.Get<uint>("ReadRevision")==before[0]&&diagnostics.Get<uint>("ReadRevision")==before[0]) {
                    if(status.Get<uint>("ContractVersion")!=3||diagnostics.Get<uint>("InterfaceVersion")!=3)
                        throw new InvalidDataException("UDT status/diagnostics require PLC contract v3.");
                    _=ToFrame(status);return(status,diagnostics);
                }
            }
            if(attempt+1<options.SnapshotAttempts)await Task.Delay(10,ct);
        }
        throw new IOException("UDT STS/DIAG revisions are odd, changed or inconsistent.");
    }
    private static PlcFrame ToFrame(LabellerUdtValue s) {
        var cycle=(ApplicatorStep)s.Get<byte>("CycleState");
        if(!Enum.IsDefined(cycle))throw new InvalidDataException("Invalid labeller cycle state.");
        return new(s.Get<uint>("RequestSequence"),s.Get<bool>("Request"),s.Get<bool>("Ready"),s.Get<bool>("LabelReady"),s.Get<bool>("Fault"),
            s.Get<uint>("UnitNumber"),s.Get<uint>("PrintedSequence"),s.Get<uint>("AppliedSequence"),
            s.Get<bool>("ProgramRunning"),s.Get<uint>("Heartbeat"),s.Get<uint>("RunEpoch"),s.Get<string>("ProductCode"),
            s.Get<bool>("ApplyRequest"),s.Get<uint>("ApplyRequestSequence"),s.Get<uint>("PrintPermitSequence"),cycle,
            (ApplicatorFault)s.Get<ushort>("FaultCode"),s.Get<bool>("HomePosition"),s.Get<bool>("PadContact"),s.Get<bool>("LowerPosition"),
            s.Get<bool>("PrintFinished"),s.Get<bool>("LabelPresent"),s.Get<uint>("ContractVersion"));
    }
    private async Task<LabellerUdtValue> ReadWritableAsync(string name,OpcUaNodeAddress root,OpcUaNodeAddress revision,bool allowOdd,CancellationToken ct) {
        string member=name=="HMI_SET"?"SetRevision":"CommandRevision";
        for(int attempt=0;attempt<options.SnapshotAttempts;attempt++) {
            uint before=(await RevisionsAsync([revision],ct))[0];
            if(allowOdd||(before&1)==0) {
                var values=await access.ReadAsync([root],ct);
                if(values.Length!=1)throw new IOException("UDT response length mismatch.");
                var value=codec.Decode(name,values[0]);
                uint after=(await RevisionsAsync([revision],ct))[0];
                if(before==after&&value.Get<uint>(member)==before)return value;
            }
            if(attempt+1<options.SnapshotAttempts)await Task.Delay(10,ct);
        }
        throw new IOException($"{name}: unstable/incomplete revision.");
    }
    public async Task WriteAsync(PlcCommand command,CancellationToken ct) {
        bool line=options.Role is PlcRole.RollLine or PlcRole.PalletLine;
        bool validCode=line?command.Code is PlcCommandCode.Complete or PlcCommandCode.Reject or PlcCommandCode.Prepared:
            command.Code is PlcCommandCode.AnnouncePrint or PlcCommandCode.Apply or PlcCommandCode.Reset;
        if(!validCode||command.JobSequence==0||command.ExpectedRunEpoch==0)
            throw new ArgumentException("Labeller command requires v3 code, nonzero job and confirmed RUN epoch.");
        await _gate.WaitAsync(ct);
        try {
            var current=await ReadWritableAsync("HMI_CMD",_nodes.HmiCmd,_nodes.CommandRevision,true,ct);
            var(preparing,committed)=Next(current.Get<uint>("CommandRevision"));
            // Preserve PcHeartbeat and ALL manual requests; one service owns every command write.
            var payload=current.With(("CommandRevision",preparing),("ContractToken",committed^0x504C0003u),
                ("JobSequence",command.JobSequence),("CommandCode",(byte)command.Code),
                ("RequestSequence",command.RequestSequence),("RunEpoch",command.ExpectedRunEpoch));
            ExtensionObject encoded=codec.Encode(payload); // Validate before any write.
            await WriteCheckedAsync([new(_nodes.CommandRevision,preparing)],ct);
            await WriteCheckedAsync([new(_nodes.HmiCmd,encoded)],ct);
            await WriteCheckedAsync([new(_nodes.CommandRevision,committed)],ct);
        } finally {_gate.Release();}
    }
    public async Task<uint> WriteSettingsAsync(LabellerUdtValue settings,uint expectedRevision,uint expectedRunEpoch,CancellationToken ct) {
        if(settings.Name!="HMI_SET"||expectedRunEpoch==0)throw new ArgumentException("Expected HMI_SET and confirmed RUN epoch.");
        ValidateSettings(settings);
        await _gate.WaitAsync(ct);
        try {
            var state=(await ReadStateAsync(ct)).Status;
            if(!state.Get<bool>("ProgramRunning")||state.Get<uint>("RunEpoch")!=expectedRunEpoch||state.Get<bool>("Busy")||
                state.Get<byte>("CycleState") is not (0 or 250)||
                new[]{"BlowActive","VacuumActive","ForwardActive","BackActive"}.Any(x=>state.Get<bool>(x)))
                throw new InvalidOperationException("Settings require the same RUN epoch, idle/fault and all outputs off.");
            var command=await ReadWritableAsync("HMI_CMD",_nodes.HmiCmd,_nodes.CommandRevision,true,ct);
            if(new[]{"ManualBlow","ManualVacuum","ManualForward","ManualBack"}.Any(x=>command.Get<bool>(x)))
                throw new InvalidOperationException("Clear manual requests before changing PLC settings.");
            var current=await ReadWritableAsync("HMI_SET",_nodes.HmiSet,_nodes.SetRevision,false,ct);
            if(current.Get<uint>("SetRevision")!=expectedRevision||settings.Get<uint>("SetRevision")!=expectedRevision)
                throw new InvalidOperationException("PLC settings changed; reload before saving.");
            var(preparing,committed)=Next(expectedRevision);
            var encoded=codec.Encode(settings.With(("SetRevision",preparing)));
            await WriteCheckedAsync([new(_nodes.SetRevision,preparing)],ct);
            await WriteCheckedAsync([new(_nodes.HmiSet,encoded)],ct);
            await WriteCheckedAsync([new(_nodes.SetRevision,committed)],ct);
            return committed; // Acceptance is later confirmed by HMI_DIAG.SettingsAppliedRevision/SettingsValid.
        } finally {_gate.Release();}
    }
    private static void ValidateSettings(LabellerUdtValue s) {
        new ApplicatorParameters {
            BlowLeadMs=s.Get<int>("BlowLead_ms"),PrintTimeoutMs=s.Get<int>("PrintTimeout_ms"),
            LabelArrivalTimeoutMs=s.Get<int>("LabelArrivalTimeout_ms"),ForwardTimeoutMs=s.Get<int>("ForwardTimeout_ms"),
            ReturnTimeoutMs=s.Get<int>("ReturnTimeout_ms"),LabelReleaseDelayMs=s.Get<int>("LabelReleaseDelay_ms")
        }.Validate();
        if(s.Get<int>("AwaitApplyTimeout_ms") is <1000 or >3600000||s.Get<int>("ManualMaxOn_ms") is <100 or >10000||
            s.Get<int>("PcWatchdogTimeout_ms") is <1000 or >60000||s.Get<bool>("PcWatchdogEnabled"))
            throw new ArgumentException("Invalid PLC settings; PC heartbeat sender is not enabled in this client.");
    }
    private static (uint Preparing,uint Committed) Next(uint revision) {
        uint baseline=unchecked(revision+(revision&1));return(unchecked(baseline+1),unchecked(baseline+2));
    }
    public async Task SetServiceOutputAsync(string name,bool active,CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {await _serviceIo.SetServiceOutputAsync(name,active,ct);}finally {_gate.Release();}
    }
    private async Task<uint[]> RevisionsAsync(OpcUaNodeAddress[] nodes,CancellationToken ct) {
        var values=await access.ReadAsync(nodes,ct);
        if(values.Length!=nodes.Length)throw new IOException("UDT revision response length mismatch.");
        return values.Select(v=>StatusCode.IsGood(v.StatusCode)&&v.Value is uint n?n:
            throw new InvalidDataException("UDT revision must be Good UInt32.")).ToArray();
    }
    private async Task WriteCheckedAsync(OpcUaWrite[] values,CancellationToken ct) {
        ct.ThrowIfCancellationRequested();var result=await access.WriteAsync(values,ct);
        if(result.Length!=values.Length||result.Any(s=>s!=StatusCodes.Good))
            throw new IOException("UDT write requires synchronous Good for every value; no commit/retry follows a failed phase.");
    }
}
