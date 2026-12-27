using PackLabelling.Contracts;

namespace PackLabelling.Core;

public sealed record PlcFrame(uint RequestSequence, bool Request, bool Ready, bool LabelReady,
    bool Fault, uint UnitNumber, uint PrintedSequence, uint AppliedSequence,
    bool ProgramRunning, uint Heartbeat, uint RunEpoch,
    string ProductCode="100241",bool ApplyRequest=false,uint ApplyRequestSequence=0,uint PrintPermitSequence=0,
    ApplicatorStep Cycle=ApplicatorStep.Idle,ApplicatorFault FaultCode=ApplicatorFault.None,
    bool HomePosition=true,bool PadContact=false,bool LowerPosition=false,bool PrintFinished=false,bool LabelPresent=false,uint ContractVersion=4) {
    public DiscreteSignal[] ServiceInputs {get;init;}=[];
    public DiscreteSignal[] ServiceOutputs {get;init;}=[];
    public bool ServiceModeActive {get;init;}
    public bool? PcHeartbeatHealthy {get;init;}
    public bool? CpuErrorActive {get;init;}
    public bool? CpuRunActive {get;init;}
    public PlcFirmwareVersion? FirmwareVersion {get;init;}
    public bool UsesAllocatedWinderCycle=>ContractVersion is 5 or 6;
    public uint WinderSession {get;init;}
    public uint WinderOffer {get;init;}
    public bool WinderOfferActive {get;init;}
}
public sealed record PlcCommand(PlcCommandCode Code, uint JobSequence, uint RequestSequence = 0, uint ExpectedRunEpoch=0,byte Area=0);
public sealed record PcPlcStatus(uint Heartbeat,uint RunEpoch,bool MarkingEnabled,byte Area=0);
public sealed record PlcPermit(PlcFrame Frame,long Generation);
public sealed record RequestRecord(string Key, RequestStage Stage, string? UnitIdentity=null);
public sealed record PrintJob(Guid Id, string RequestKey, MarkerId Marker, UnitData Unit, uint Sequence, JobStage Stage,DateTimeOffset CreatedUtc=default,Guid? RetryRoot=null,int ApplicationAttempt=1,string? OriginalRequestKey=null) {
    public UnitData? RetrySourceUnit {get;init;}
}
public sealed record PrintPayload(PrintJob Job,byte[] Bytes,WindowsMediaFormat? WindowsMedia=null);

public interface IPlcTransport : IAsyncDisposable {
    PlcCpuStatus CpuStatus=>new(PlcCpuMode.Unknown);
    Task PollCpuStatusAsync(CancellationToken ct)=>Task.CompletedTask;
    Task ConnectAsync(CancellationToken ct);
    Task<PlcFrame> ReadAsync(CancellationToken ct);
    Task<PlcFrame> ReadAreaAsync(byte area,CancellationToken ct)=>area==0?ReadAsync(ct):throw new NotSupportedException("Вторая область линии не настроена.");
    Task WriteAsync(PlcCommand command, CancellationToken ct);
    // Called at the last point before the command can be accepted by the PLC.
    // A transport without a commit protocol must treat the whole write as ambiguous.
    Task WriteAsync(PlcCommand command, Action? beforeCommit, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        beforeCommit?.Invoke();
        return WriteAsync(command,ct);
    }
    Task PublishPcStatusAsync(PcPlcStatus status,CancellationToken ct)=>throw new NotSupportedException("Передача состояния ПК не поддерживается этим ПЛК.");
    void Abort();
    Task SetServiceOutputAsync(string name,bool active,CancellationToken ct)=>throw new NotSupportedException("Сервисные выходы не поддерживаются этим ПЛК.");
}
public interface IPrinterTransport {
    Task SendAsync(byte[] bytes, Guid jobId, CancellationToken ct);
    Task SendAsync(byte[] bytes,Guid jobId,WindowsMediaFormat? media,CancellationToken ct)=>SendAsync(bytes,jobId,ct);
}
public interface IProductionRepository {
    Task<UnitData?> ReadFrozenPalletAsync(string number,string productCode,CancellationToken ct)=>Task.FromResult<UnitData?>(null);
    Task<ProductData> GetProductAsync(string code, CancellationToken ct);
    Task<UnitData> GetUnitAsync(UnitKind kind, string number, CancellationToken ct);
    Task<RequestRecord?> ReadRequestAsync(string key,CancellationToken ct);
    Task<RequestRecord> AcceptRequestAsync(string key, CancellationToken ct, string? unitIdentity=null);
    Task<bool> TryStartRequestAsync(string key, CancellationToken ct);
    Task SetRequestStageAsync(string key, RequestStage stage, CancellationToken ct);
    Task<PrintJob> GetOrCreateJobAsync(string key, MarkerId marker, UnitData unit, CancellationToken ct);
    Task SetJobStageAsync(Guid id, JobStage stage, string? error, CancellationToken ct);
    Task<uint> NextSequenceAsync(CancellationToken ct);
    Task<uint> AllocateWinderCycleAsync(string offerKey,string unitIdentity,CancellationToken ct,uint expected=0)=>
        throw new NotSupportedException("Хранилище номеров циклов намотчика не настроено.");
    Task RecoverAsync(CancellationToken ct);
    Task<bool> PingAsync(CancellationToken ct);
    Task<PrintHistoryRow[]> ReadHistoryAsync(CancellationToken ct);
}
public interface IRollRecoveryStore {
    Task<RollRecoveryView[]> ReadRollRecoveriesAsync(CancellationToken ct);
    Task ConfirmManualRollAppliedAsync(Guid jobId,CancellationToken ct);
    Task DiscardUnappliedRollAsync(Guid jobId,CancellationToken ct);
    Task<PrintJob> CreateApplicationRetryAsync(Guid failedJobId,CancellationToken ct,string? lineRequestKey=null)=>throw new NotSupportedException("Хранилище повторов не настроено.");
}
public interface IPrintRenderer {
    Task<byte[]> RenderAsync(PrintJob job, CancellationToken ct);
}
public interface IPrintTemplateValidator {
    void ValidateTemplate(UnitData unit,MarkerId marker);
}

public sealed record ReferenceBatch(ProductData[] Products,UnitData[] Units,DateTimeOffset FetchedUtc);
public sealed record UnitReference(UnitKind Kind,string Number);
public sealed record ReferenceDemand(string[] ProductCodes,UnitReference[] Units);
public sealed record ReplicatedPrintJob(PrintJob Job,string StationId,long Version,DateTimeOffset UpdatedUtc,
    DateTimeOffset? SentUtc,DateTimeOffset? PrintedUtc,DateTimeOffset? AppliedUtc,string? Error,bool ManualApplied=false,string? Qr=null);

public interface ILocalReplicationStore {
    ReferenceDemand GetReferenceDemand();
    Task<ReplicatedPrintJob[]> ReadPendingAsync(int limit,CancellationToken ct);
    Task AcknowledgeAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct);
    Task<long> PendingCountAsync(CancellationToken ct);
    Task CacheAsync(ReferenceBatch batch,CancellationToken ct);
}
public interface IRemoteProductionStore {
    Task<bool> PingAsync(CancellationToken ct);
    Task WriteJobsAsync(IReadOnlyList<ReplicatedPrintJob> records,CancellationToken ct);
    Task<ReferenceBatch> ReadReferencesAsync(IReadOnlyList<string> productCodes,int unitLimitPerProduct,ReferenceDemand demand,CancellationToken ct);
}
public sealed class ReferenceDataUnavailableException(string message) : InvalidOperationException(message);


