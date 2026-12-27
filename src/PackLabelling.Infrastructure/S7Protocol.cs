using System.Buffers.Binary;
using PackLabelling.Contracts;
using PackLabelling.Core;

namespace PackLabelling.Infrastructure;

internal sealed class S7Protocol(PlcOptions options,
    Func<int,int,CancellationToken,Task<byte[]>> read,
    Func<int,byte[],CancellationToken,Task> write,
    Func<int,int,bool,CancellationToken,Task> writeBit) {
    private readonly SemaphoreSlim _gate=new(1,1);
    private LabellerUdtValue? _lastStatus;
    private uint _pcRevision;
    private bool? _lastPublishedMarking;
    private byte[]? _lastCommandBody;
    internal Action<PlcDbSnapshot>? SnapshotRead;
    private static readonly (string Name,string Field)[] Inputs=[("Дома","HomePosition"),("Этикетка","LabelPresent"),("Подушка","PadContact"),("Нижнее положение","LowerPosition")];
    private static readonly (string Name,string Field)[] Outputs=[("Поддув","Blow"),("Вакуум","Vacuum"),("Вперёд","Forward"),("Назад","Back")];
    private bool IsLine=>options.Role is PlcRole.RollLine or PlcRole.PalletLine;

    public async Task ValidateInitialValuesAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {
            await ReadWritableAsync("HMI_SET",true,ct);
            _pcRevision=(await ReadWritableAsync("HMI_CMD",true,ct)).Get<uint>("PcStateRevision");
            await ReadStateAsync(ct);
        } finally {_gate.Release();}
    }
    public async Task<PlcFrame> ReadAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {
            var value=await ReadStateAsync(ct);
            var diagnostics=value.Diagnostics;
            var frame=ToFrame(value.Status) with{
                PcHeartbeatHealthy=diagnostics.Get<bool>("PcHeartbeatHealthy"),
                CpuErrorActive=diagnostics.Get<bool>("CpuErrorKnown")?diagnostics.Get<bool>("CpuErrorActive"):null,
                CpuRunActive=diagnostics.Get<bool>("CpuRunKnown")?diagnostics.Get<bool>("CpuRunActive"):null,
                FirmwareVersion=!IsLine&&diagnostics.Get<bool>("FirmwareVersionKnown")?
                    new(diagnostics.Get<byte>("FirmwareMajor"),diagnostics.Get<byte>("FirmwareMinor")):null
            };
            if(!frame.ServiceModeActive)return frame;
            int offset=S7NativeCodec.Address("HMI_CMD","ManualForward").Byte-S7NativeCodec.Shape("HMI_CMD").Offset;
            byte requests=_lastCommandBody![offset];
            return frame with {ServiceOutputs=frame.ServiceOutputs.Zip(Outputs,(signal,output)=>signal with{
                Requested=(requests&(1<<S7NativeCodec.Address("HMI_CMD","Manual"+output.Field).Bit))!=0
            }).ToArray()};
        } finally {_gate.Release();}
    }
    public async Task<LabellerUdtValue> ReadDiagnosticsAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {return (await ReadStateAsync(ct)).Diagnostics;}finally {_gate.Release();}
    }
    public async Task<LabellerUdtValue> ReadSettingsAsync(CancellationToken ct) {
        await _gate.WaitAsync(ct);
        try {return await ReadWritableAsync("HMI_SET",false,ct);}finally {_gate.Release();}
    }
    private async Task<uint> RevisionAsync(string root,string field,CancellationToken ct) {
        byte[] bytes=await read(S7NativeCodec.Address(root,field).Byte,4,ct);
        if(bytes.Length!=4)throw new IOException("Неполная ревизия S7.");
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }
    private Task<byte[]> BodyAsync(string root,CancellationToken ct) {
        var shape=S7NativeCodec.Shape(root);return read(shape.Offset,shape.Size,ct);
    }
    private static uint BodyRevision(string root,string field,byte[] body) {
        var shape=S7NativeCodec.Shape(root);
        if(body.Length!=shape.Size)throw new IOException("Неполный снимок S7.");
        return BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(shape.Fields.Single(f=>f.Name==field).Offset,4));
    }
    private async Task<(LabellerUdtValue Status,LabellerUdtValue Diagnostics)> ReadStateAsync(CancellationToken ct) {
        uint revision=0,after=0,statusRevision=0,diagnosticRevision=0;
        for(int attempt=0;attempt<options.SnapshotAttempts;attempt++) {
            var sts=S7NativeCodec.Shape("HMI_STS");var diag=S7NativeCodec.Shape("HMI_DIAG");
            byte[] body=await read(0,diag.Offset+diag.Size,ct);
            if(body.Length!=diag.Offset+diag.Size)throw new IOException("Неполный снимок S7.");
            S7NativeCodec.ValidateHeader(body.AsSpan(0,28).ToArray());
            byte[] statusBody=body.AsSpan(sts.Offset,sts.Size).ToArray(),diagBody=body.AsSpan(diag.Offset,diag.Size).ToArray();
            revision=statusRevision=BodyRevision("HMI_STS","ReadRevision",statusBody);
            diagnosticRevision=BodyRevision("HMI_DIAG","ReadRevision",diagBody);
            if((revision&1)==0&&diagnosticRevision==revision) {
                after=await RevisionAsync("HMI_STS","ReadRevision",ct);
                if(revision==after&&statusRevision==revision&&diagnosticRevision==revision) {
                    var status=S7NativeCodec.Decode("HMI_STS",statusBody);var diagnostics=S7NativeCodec.Decode("HMI_DIAG",diagBody);
                    if(status.Get<uint>("ContractVersion")==0||diagnostics.Get<uint>("InterfaceVersion")==0)
                        throw new InvalidDataException("Блок обмена ПЛК не инициализирован. Проверьте безусловный вызов FB и подключение FirstScan; режим RUN CPU сам по себе не инициализирует HMI_STS.");
                    uint version=status.Get<uint>("ContractVersion");
                    if((version!=4&&!(options.Role==PlcRole.RollLine&&version is 5 or 6))||diagnostics.Get<uint>("InterfaceVersion")!=version)
                        throw new InvalidDataException($"Несовместимый S7-контракт ПЛК: STS={version}, DIAG={diagnostics.Get<uint>("InterfaceVersion")}.");
                    _=ToFrame(status);_lastStatus=status;
                    var command=S7NativeCodec.Shape("HMI_CMD");
                    _lastCommandBody=body.AsSpan(command.Offset,command.Size).ToArray();
                    LabellerUdtValue[] blocks=SnapshotRead is null?[]:S7NativeCodec.Structures.Select(shape=>S7NativeCodec.Decode(shape.Name,body.AsSpan(shape.Offset,shape.Size).ToArray())).ToArray();
                    SnapshotRead?.Invoke(new(DateTimeOffset.UtcNow,blocks.ToDictionary(x=>x.Name,x=>x.Fields.ToDictionary(
                        f=>f.Key,f=>Convert.ToString(f.Value,System.Globalization.CultureInfo.InvariantCulture)??""))));
                    return(status,diagnostics);
                }
            }
            if(attempt+1<options.SnapshotAttempts)await Task.Delay(10,ct);
        }
        string revisions=(revision&1)!=0?$"ReadRevision={revision} (нечётная)":$"до={revision}, STS={statusRevision}, DIAG={diagnosticRevision}, после={after}";
        throw new InvalidDataException($"Не получен согласованный снимок STS/DIAG S7 за {options.SnapshotAttempts} попыток: {revisions}.");
    }
    private PlcFrame ToFrame(LabellerUdtValue s) {
        var cycle=(ApplicatorStep)s.Get<byte>("CycleState");
        if(!Enum.IsDefined(cycle))throw new InvalidDataException("Некорректный этап аппликатора.");
        var frame=new PlcFrame(s.Get<uint>("RequestSequence"),s.Get<bool>("Request"),s.Get<bool>("Ready"),s.Get<bool>("LabelReady"),s.Get<bool>("Fault"),
            s.Get<uint>("UnitNumber"),s.Get<uint>("PrintedSequence"),s.Get<uint>("AppliedSequence"),
            s.Get<bool>("ProgramRunning"),s.Get<uint>("Heartbeat"),s.Get<uint>("RunEpoch"),s.Get<string>("ProductCode"),
            s.Get<bool>("ApplyRequest"),s.Get<uint>("ApplyRequestSequence"),s.Get<uint>("PrintPermitSequence"),cycle,
            (ApplicatorFault)s.Get<ushort>("FaultCode"),s.Get<bool>("HomePosition"),s.Get<bool>("PadContact"),s.Get<bool>("LowerPosition"),
            s.Get<bool>("PrintFinished"),s.Get<bool>("LabelPresent"),s.Get<uint>("ContractVersion"));
        if(options.Role==PlcRole.RollLine&&frame.UsesAllocatedWinderCycle)
            return frame with{WinderSession=s.Get<uint>("PrintPermitSequence"),
                WinderOffer=s.Get<uint>("ActiveJobSequence"),WinderOfferActive=s.Get<bool>("MachinePermit")};
        if(options.Role==PlcRole.RollLine&&frame is {Request:true,ApplyRequest:true,ApplyRequestSequence:0})
            frame=frame with{ApplyRequestSequence=frame.RequestSequence};
        return IsLine?frame:frame with{ServiceModeActive=s.Get<bool>("ServiceModeActive"),
            ServiceInputs=Inputs.Select(x=>new DiscreteSignal(x.Name,s.Get<bool>(x.Field))).ToArray(),
            ServiceOutputs=Outputs.Select(x=>new DiscreteSignal(x.Name,s.Get<bool>(x.Field+"Active"))).ToArray()};
    }
    private async Task<LabellerUdtValue> ReadWritableAsync(string root,bool allowOdd,CancellationToken ct) {
        string member=root=="HMI_SET"?"SetRevision":"CommandRevision";
        for(int attempt=0;attempt<options.SnapshotAttempts;attempt++) {
            uint before=await RevisionAsync(root,member,ct);
            if(allowOdd||(before&1)==0) {
                byte[] body=await BodyAsync(root,ct);uint after=await RevisionAsync(root,member,ct);
                if(before==after&&BodyRevision(root,member,body)==before)return S7NativeCodec.Decode(root,body);
            }
            if(attempt+1<options.SnapshotAttempts)await Task.Delay(10,ct);
        }
        throw new IOException(root+": незавершённая или изменяющаяся ревизия.");
    }
    public async Task WriteAsync(PlcCommand command,CancellationToken ct,Action? beforeCommit=null) {
        bool valid=IsLine?command.Code is PlcCommandCode.Complete or PlcCommandCode.Reject or PlcCommandCode.Prepared:
            command.Code is PlcCommandCode.AnnouncePrint or PlcCommandCode.Apply or PlcCommandCode.Reset;
        if(command.Code==PlcCommandCode.AssignWinderCycle)
            valid=options.Role==PlcRole.RollLine&&_lastStatus?.Get<uint>("ContractVersion") is 5 or 6;
        if(command.Code==PlcCommandCode.ReofferWinderCycle)
            valid=options.Role==PlcRole.RollLine&&_lastStatus?.Get<uint>("ContractVersion")==6&&command.RequestSequence!=0;
        if(!valid||command.JobSequence==0||command.ExpectedRunEpoch==0)
            throw new ArgumentException("Команда требует корректный код, номер задания и подтверждённую RUN-эпоху.");
        await _gate.WaitAsync(ct);
        try {
            var current=await ReadWritableAsync("HMI_CMD",true,ct);
            var(preparing,committed)=Next(current.Get<uint>("CommandRevision"));
            var payload=current.With(("CommandRevision",preparing),("ContractToken",committed^0x504C0004u),
                ("JobSequence",command.JobSequence),("CommandCode",(byte)command.Code),
                ("RequestSequence",command.RequestSequence),("RunEpoch",command.ExpectedRunEpoch));
            if(command.Code==PlcCommandCode.Reset)
                payload=payload.With(("ManualBlow",false),("ManualVacuum",false),("ManualForward",false),("ManualBack",false));
            await CommitAsync(payload,"CommandRevision",preparing,committed,ct,beforeCommit);
        } finally {_gate.Release();}
    }
    private async Task CommitAsync(LabellerUdtValue value,string member,uint preparing,uint committed,CancellationToken ct,Action? beforeCommit=null) {
        byte[] body=S7NativeCodec.Encode(value);int offset=S7NativeCodec.Address(value.Name,member).Byte;
        byte[] odd=new byte[4],even=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(odd,preparing);BinaryPrimitives.WriteUInt32BigEndian(even,committed);
        ct.ThrowIfCancellationRequested();await write(offset,odd,ct);
        ct.ThrowIfCancellationRequested();await write(S7NativeCodec.Shape(value.Name).Offset,body,ct);
        ct.ThrowIfCancellationRequested();
        beforeCommit?.Invoke();
        await write(offset,even,ct);
    }
    public async Task PublishPcStatusAsync(PcPlcStatus value,CancellationToken ct) {
        if(value.RunEpoch==0)throw new ArgumentException("Состояние ПК требует подтверждённую RUN-эпоху.");
        await _gate.WaitAsync(ct);
        try {
            var status=_lastStatus??throw new IOException("Состояние блока ПЛК ещё не прочитано.");
            if(!status.Get<bool>("ProgramRunning")||status.Get<uint>("RunEpoch")!=value.RunEpoch)
                throw new IOException("ПЛК перезапущен перед передачей состояния ПК.");
            if(!IsLine&&value.MarkingEnabled&&(_lastPublishedMarking!=true||status.Get<bool>("ServiceModeActive"))) {
                foreach(var (_,field) in Outputs) {
                    var command=S7NativeCodec.Address("HMI_CMD","Manual"+field);
                    await writeBit(command.Byte,command.Bit,false,ct);
                }
            }
            var(preparing,committed)=Next(_pcRevision);
            byte[] counter=new byte[4],state=new byte[6],revision=new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(counter,value.Heartbeat);
            BinaryPrimitives.WriteUInt32BigEndian(state,value.RunEpoch);
            state[4]=value.MarkingEnabled?(byte)1:(byte)0;
            int rev=S7NativeCodec.Address("HMI_CMD","PcStateRevision").Byte;
            int heartbeat=S7NativeCodec.Address("HMI_CMD","PcHeartbeat").Byte;
            int stateOffset=S7NativeCodec.Address("HMI_CMD","PcRunEpoch").Byte;
            BinaryPrimitives.WriteUInt32BigEndian(revision,preparing);
            ct.ThrowIfCancellationRequested();await write(rev,revision,ct);
            ct.ThrowIfCancellationRequested();await write(heartbeat,counter,ct);
            // Six bytes contain the epoch, packed mode bits and one padding byte.
            ct.ThrowIfCancellationRequested();await write(stateOffset,state,ct);
            BinaryPrimitives.WriteUInt32BigEndian(revision,committed);
            ct.ThrowIfCancellationRequested();await write(rev,revision,ct);
            _pcRevision=committed;
            _lastPublishedMarking=value.MarkingEnabled;
        } finally {_gate.Release();}
    }
    public async Task<uint> WriteSettingsAsync(LabellerUdtValue settings,uint expectedRevision,uint expectedRunEpoch,CancellationToken ct) {
        if(settings.Name!="HMI_SET"||expectedRunEpoch==0)throw new ArgumentException("Требуются HMI_SET и подтверждённая RUN-эпоха.");
        ValidateSettings(settings);_=S7NativeCodec.Encode(settings);
        await _gate.WaitAsync(ct);
        try {
            var status=(await ReadStateAsync(ct)).Status;
            if(!status.Get<bool>("ProgramRunning")||status.Get<uint>("RunEpoch")!=expectedRunEpoch||status.Get<bool>("Busy")||
                status.Get<byte>("CycleState") is not (0 or 250)||Outputs.Any(x=>status.Get<bool>(x.Field+"Active")))
                throw new InvalidOperationException("Изменение настроек требует подтверждённой RUN-эпохи, простоя и выключенных выходов.");
            var command=await ReadWritableAsync("HMI_CMD",true,ct);
            if(Outputs.Any(x=>command.Get<bool>("Manual"+x.Field)))throw new InvalidOperationException("Сначала выключите ручные запросы выходов.");
            var current=await ReadWritableAsync("HMI_SET",false,ct);
            if(current.Get<uint>("SetRevision")!=expectedRevision||settings.Get<uint>("SetRevision")!=expectedRevision)
                throw new InvalidOperationException("Настройки ПЛК изменились. Перечитайте их перед сохранением.");
            var(preparing,committed)=Next(expectedRevision);
            await CommitAsync(settings.With(("SetRevision",preparing)),"SetRevision",preparing,committed,ct);return committed;
        } finally {_gate.Release();}
    }
    private static void ValidateSettings(LabellerUdtValue s) {
        new ApplicatorParameters{BlowLeadMs=s.Get<int>("BlowLead_ms"),PrintTimeoutMs=s.Get<int>("PrintTimeout_ms"),
            ForwardTimeoutMs=s.Get<int>("ForwardTimeout_ms"),
            ReturnTimeoutMs=s.Get<int>("ReturnTimeout_ms"),LabelReleaseDelayMs=s.Get<int>("LabelReleaseDelay_ms")}.Validate();
        if(s.Get<int>("AwaitApplyTimeout_ms") is <1000 or >3600000||s.Get<int>("ManualMaxOn_ms") is <100 or >10000||
            s.Get<int>("PcWatchdogTimeout_ms") is <1000 or >60000||!s.Get<bool>("PcWatchdogEnabled"))
            throw new ArgumentException("Некорректные настройки. Контроль связи с ПК должен быть включён.");
    }
    private static (uint Preparing,uint Committed) Next(uint revision) {
        uint baseline=unchecked(revision+(revision&1));return(unchecked(baseline+1),unchecked(baseline+2));
    }
    public async Task SetServiceOutputAsync(string name,bool active,CancellationToken ct) {
        var target=Outputs.SingleOrDefault(x=>x.Name==name);
        if(IsLine||target.Field is null)throw new InvalidOperationException("Неизвестный сервисный выход: "+name);
        await _gate.WaitAsync(ct);
        try {
            if(active) {
                var status=(await ReadStateAsync(ct)).Status;
                if(!status.Get<bool>("ServiceModeActive")||!status.Get<bool>("ProgramRunning")||status.Get<bool>("Busy"))
                    throw new InvalidOperationException("Включение выхода требует сервисного режима и простоя ПЛК.");
            }
            if(active&&target.Field=="Forward") {
                await WriteManualBitAsync("Blow",false,ct);
                await WriteManualBitAsync("Back",false,ct);
            } else if(active&&target.Field=="Back") {
                await WriteManualBitAsync("Vacuum",false,ct);
                await WriteManualBitAsync("Forward",false,ct);
            }
            await WriteManualBitAsync(target.Field,active,ct);
        } finally {_gate.Release();}
    }
    private Task WriteManualBitAsync(string field,bool active,CancellationToken ct) {
        var address=S7NativeCodec.Address("HMI_CMD","Manual"+field);
        return writeBit(address.Byte,address.Bit,active,ct);
    }
}

