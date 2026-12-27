using System.Text.Json;
using System.Text.Json.Serialization;

namespace PackLabelling.Contracts;

public enum MarkerId { Roll, PalletSide1, PalletSide2 }
public enum UnitKind { Roll, Pallet }
public enum PlcRole { RollLine, PalletLine, RollApplicator, PalletSide1Applicator, PalletSide2Applicator, PalletSide2Line }
public enum JobStage { Queued, Sending, Sent, Printed, Applied, Failed, Uncertain }
public enum RequestStage { Queued, Running, Completed, Faulted, Uncertain }
public enum CommandKind { Snapshot, Start, Pause, Print, Apply, Reset, SelectProduct, Preview, SetMarking, LookupBatchProduct, ConfirmBatchProduct, GetEquipmentSettings, SaveEquipmentSettings, ListLocalArticles, SetServiceOutput, ConfirmManualRollApplied, ListWindowsPrinters, RetryApplication, CreateManualArticle, SaveApplicationSettings, StopForSettings, ReadArticlePreview, ReadArticleForEdit, UpdateLocalArticle, ReadPlcTrace, ReadApplicatorJournal, ListLocalBatches, DeleteLocalArticle, ReadPlcDb, ReadSelectedTemplatePreview, ListArticleTemplates, SetManualTemplateMode, RestartEquipmentService, ReadCurrentErpBatch, AddLocalBatch, PrintAndApply, CheckDatabaseConnections, ReconcilePrintedRolls, ListPreviewPrinters, PrintPreviewImage, SelectManualBatch, DeleteLocalBatch, ListBatchProducts, SendPrintedRolls, OperatorPresence }
public enum NetworkDeviceKind { Plc, Printer, WindowsPrinter }
public sealed record DeviceAddress(NetworkDeviceKind Kind,string Id,string IpAddress,int Port);
public sealed record EquipmentConnectionSettings(int LineNumber,DeviceAddress[] Devices);
public sealed record EquipmentSettingsView(long Revision,EquipmentConnectionSettings Values,int ActiveLineNumber,bool RestartRequired,bool CanSave,string? Message,DateTimeOffset? UpdatedUtc=null);
public sealed record ConfigurationStateView(int LineNumber,bool Changing,bool RestartRequired,string? Error=null) {public bool Blocked=>Changing||RestartRequired;}
public enum PlcCommandCode : byte { AnnouncePrint = 1, Apply = 2, Reset = 3, Complete = 4, Reject = 5, Prepared = 6, AssignWinderCycle = 7, ReofferWinderCycle = 8 }
public enum PlcExecutionState { NoConnection, AwaitingHeartbeat, Running, Stopped, HeartbeatLost, ProtocolError }

public sealed record ProductData(string Code, string Name, string Batch, DateOnly BatchDate);
public sealed record UnitData(UnitKind Kind, string Number, ProductData Product, decimal LengthMetres, int RollCount) {
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LabelFieldsConverter))]
    public System.Collections.Immutable.ImmutableSortedDictionary<string,string>? LabelFields {get;init;}
}
public sealed record JournalEntry(long Id, DateTimeOffset Time, string Zone, string Message, string State);
public sealed record PrintHistoryRow(Guid Id,DateTimeOffset Time,MarkerId Marker,string UnitNumber,JobStage Stage,bool? Synchronized=null,string? Qr=null);
public sealed record DatabaseConnectionCheck(bool Connected,string? Error=null);
public sealed record DatabaseConnectionChecks(DatabaseConnectionCheck Local,DatabaseConnectionCheck Remote);
public sealed record DatabaseSyncView(bool RemoteConnected,long PendingRecords,DateTimeOffset? LastSynchronizedUtc,string? Error,bool? ArticleSourceConnected=null,PrintSyncAttempt? LastAttempt=null);
public sealed record PrintSyncAttempt(DateTimeOffset StartedUtc,int Added,int Existing,int Conflicts,string? Error,int? Missing=null);
public sealed record DiscreteSignal(string Name,bool Active,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? Requested=null);
public enum PlcCpuMode { Unknown, Run, Stop, Startup }
public sealed record PlcCpuStatus(PlcCpuMode Mode,DateTimeOffset? ReadUtc=null,string? Error=null,byte? ResponseCode=null);
public sealed record PlcServiceIoView(string PlcId,bool ServiceModeActive,DiscreteSignal[] Inputs,DiscreteSignal[] Outputs);
public sealed record RollRecoveryView(Guid JobId,string UnitNumber,string ProductCode,string? QrCode,string? Reason,DateTimeOffset PrintedUtc,MarkerId Marker=MarkerId.Roll,int Attempts=1,string? LineRequestKey=null);
public sealed record MarkerView(MarkerId Id, string Title, string Side, string Phase, string Printer, string Applicator,
    bool Busy, bool CanApply, string? Error,DeviceAvailabilityView? Availability=null,string? ManualTemplateFile=null,bool UseManualTemplate=false,bool CanChangeTemplate=false,bool ManualLabelReady=false,bool? ManualCycleReady=null);
public sealed record PlcFirmwareVersion(byte Major,byte Minor) {
    public static readonly PlcFirmwareVersion RequiredApplicator=new(4,13);
    public override string ToString()=>$"{Major}.{Minor}";
}
public sealed record PlcView(string Id, PlcRole Role, bool Connected, DateTimeOffset LastSeen, string? Error,
    PlcExecutionState Execution=PlcExecutionState.NoConnection, uint? Heartbeat=null, uint? RunEpoch=null, long Generation=0,DeviceAvailabilityView? Availability=null,PlcExchangeView? Exchange=null,PlcCpuStatus? Cpu=null,PlcFirmwareVersion? FirmwareVersion=null) {
    public bool CanCommand => Connected && Execution==PlcExecutionState.Running;
    public PlcCommunicationState Communication=>Execution==PlcExecutionState.ProtocolError?PlcCommunicationState.ProtocolError:Connected?Execution switch {
        PlcExecutionState.Running=>PlcCommunicationState.Running,PlcExecutionState.Stopped=>PlcCommunicationState.Stopped,
        PlcExecutionState.HeartbeatLost=>PlcCommunicationState.HeartbeatLost,PlcExecutionState.AwaitingHeartbeat=>PlcCommunicationState.AwaitingHeartbeat,_=>PlcCommunicationState.Checking
    }:Availability?.Status==DeviceProbeStatus.NotConfigured?PlcCommunicationState.NotConfigured:
        Availability?.Status==DeviceProbeStatus.Unreachable?PlcCommunicationState.NoConnection:
        Execution==PlcExecutionState.HeartbeatLost?PlcCommunicationState.HeartbeatLost:
        Availability?.Status==DeviceProbeStatus.Reachable&&!string.IsNullOrWhiteSpace(Error)?PlcCommunicationState.ProtocolError:
        Availability?.Status==DeviceProbeStatus.ProbeError?PlcCommunicationState.ProbeError:
        Availability is null?PlcCommunicationState.NoConnection:PlcCommunicationState.Checking;
}
public sealed record UiSnapshot(long Revision, bool Simulation, bool Running, bool DatabaseConnected,
    ProductData Product, UnitData? Roll, UnitData? Pallet, MarkerView[] Markers, PlcView[] Plcs, JournalEntry[] Journal,PrintHistoryRow[] History,
    DatabaseSyncView? Databases=null, LabelPreviewInfo[]? Previews=null,ArticleSelectionView? Article=null, MarkingView? Marking=null,BatchChangeRequest[]? BatchChanges=null,ConfigurationStateView? Configuration=null,PlcServiceIoView[]? ServiceIo=null,RollRecoveryView[]? RollRecoveries=null,int ApplicationSettingsVersion=0,ApplicatorAlarmView[]? ApplicatorAlarms=null,OperatorProblem[]? Problems=null,string? LocalDatabaseError=null,uint? RollAtApplicator=null) {
    public LabelPreviewInfo? CurrentPrintPreview(UnitKind kind) {
        var unit=kind==UnitKind.Roll?Roll:Pallet;
        if(unit is null||unit.Product.Code!=Product.Code)return null;
        return Previews?.Where(p=>(p.Marker==MarkerId.Roll)==(kind==UnitKind.Roll)&&
            p.UnitNumber==unit.Number&&p.ProductCode==unit.Product.Code&&p.PngSha256 is not null).MaxBy(p=>p.CreatedUtc);
    }
}
public sealed record UiRequest(Guid Id, CommandKind Kind, MarkerId? Marker = null, string? ProductCode = null, Guid? JobId=null, UnitKind? UnitKind=null, bool? Enabled=null,
    BatchChangeRequest? BatchChange=null,Guid? SelectionToken=null,EquipmentConnectionSettings? EquipmentSettings=null,long? ExpectedSettingsRevision=null,int Offset=0,int PageSize=100,string? PlcId=null,string? OutputName=null,bool? OutputState=null,ManualArticleDraft? ManualArticle=null,string? ApplicationSettingsJson=null,long? ExpectedConfigurationRevision=null,string? BatchNumber=null,DateOnly? BatchDate=null,PreviewArticleSource? PreviewSource=null,string? ExpectedArticleVersion=null,string? PreviewTemplate=null, Guid? TraceSession=null, long TraceAfter=0, string? ProductEkn=null,bool CurrentErpBatchOnly=false,bool DeferRestart=false,string? ManualUnitNumber=null,LabelPreviewImage? PreviewToPrint=null,long? BatchId=null);
public sealed record BatchRegistration(long Id,bool Created);
public sealed record BatchTableRow(string? ProductEkn,string ProductCode,int? BatchNumber,DateOnly? BatchDate,bool Active,long Id=0);
public sealed record BatchTablePage(long Total,int Offset,BatchTableRow[] Rows);
public sealed record PrintedRollBatch(string Ekn,int Number,DateOnly Date);
public sealed record PrintedRollReconciliation(int Local,int WithoutQr,int AlreadyRecorded,int Added,int RemoteOnly,int Conflicts,int Missing=0);
public sealed record ArticleTablePage(long Total,int Offset,string[] Columns,string?[][] Rows);
public sealed record BatchChangeRequest(string LineId,UnitKind Kind,uint RequestSequence,string LineProductCode,string SelectedProductCode,string? ShiftKey=null,string? Reason=null);
public sealed record BatchProductCandidate(Guid Token,BatchChangeRequest Request,ProductData Product,bool Offline=false,bool NewBatchRequired=false,bool CanEditBatch=false);
public sealed record MarkingMode(bool RollEnabled=true,bool PalletEnabled=true,bool? PalletSide1Enabled=null,bool? PalletSide2Enabled=null) {
    public bool IsEnabled(MarkerId marker)=>marker switch {
        MarkerId.Roll=>RollEnabled,
        MarkerId.PalletSide1=>PalletSide1Enabled??PalletEnabled,
        MarkerId.PalletSide2=>PalletSide2Enabled??PalletEnabled,
        _=>throw new ArgumentOutOfRangeException(nameof(marker))
    };
}
public sealed record MarkingView(bool RollEnabled,bool PalletEnabled,bool RollCanChange,bool PalletCanChange,bool RollAutomaticBusy=false,bool PalletAutomaticBusy=false,bool RollAutomaticReady=false,bool PalletAutomaticReady=false,string? RollMessage=null,string? PalletMessage=null,bool? PalletSide1Enabled=null,bool? PalletSide2Enabled=null,
    bool RollDisablePending=false,bool PalletSide1DisablePending=false,bool PalletSide2DisablePending=false) {
    public bool IsEnabled(MarkerId marker)=>new MarkingMode(RollEnabled,PalletEnabled,PalletSide1Enabled,PalletSide2Enabled).IsEnabled(marker);
    public bool IsDisablePending(MarkerId marker)=>marker switch {
        MarkerId.Roll=>RollDisablePending,
        MarkerId.PalletSide1=>PalletSide1DisablePending,
        MarkerId.PalletSide2=>PalletSide2DisablePending,
        _=>throw new ArgumentOutOfRangeException(nameof(marker))
    };
}
public sealed record WindowsPrinterCatalogView(string[] Names,string Account);
public enum PreviewArticleSource { Local, ErpCurrent }
public sealed record ArticlePreviewData(ProductData Product,MarkerId Marker,Dictionary<string,string> Fields,string? ProfileJson,string[] Warnings,PreviewArticleSource Source=PreviewArticleSource.Local,string? TemplateFile=null,string? ProfileName=null);
public sealed record UiReply(Guid Id, bool Accepted, string Message, UiSnapshot Snapshot, LabelPreviewImage? Preview=null,BatchProductCandidate? BatchProduct=null,EquipmentSettingsView? EquipmentSettings=null,ArticleTablePage? Articles=null,WindowsPrinterCatalogView? WindowsPrinters=null,ArticlePreviewData? ArticlePreview=null,ArticleEditView? ArticleEdit=null, PlcTracePage? PlcTrace=null,ApplicatorJournalView? ApplicatorJournal=null,BatchTablePage? Batches=null,PlcDbSnapshot? PlcDb=null,ArticleTemplateChoices? ArticleTemplates=null,ProductData? CurrentErpBatch=null,DatabaseConnectionChecks? DatabaseConnections=null,PrintedRollReconciliation? PrintedRolls=null,PreviewPrinterChoice[]? PreviewPrinters=null,PrintHistoryRow[]? BatchProducts=null,BatchRegistration? RegisteredBatch=null,long? BatchRollCount=null);

public sealed record OperatorProblem(string Id,string Message);
public sealed record PlcDbSnapshot(DateTimeOffset ReadUtc,Dictionary<string,Dictionary<string,string>> Blocks);

public sealed record PlcExchangeView(uint? PcHeartbeat,DateTimeOffset? PcStatusSentUtc,bool? MarkingEnabled,bool? AutomaticEnabled,DiscreteSignal[] Signals,bool? PcHeartbeatHealthy=null,string? ProductCode=null,bool? CpuErrorActive=null,bool? CpuRunActive=null);

public sealed record LabelPreviewInfo(Guid JobId,MarkerId Marker,string UnitNumber,string ProductCode,string UnitSha256,
    uint Sequence,DateTimeOffset CreatedUtc,int Width,int Height,int Dpi,int Rotation,string Language,
    string[] Warnings,string PrnSha256,string? PngSha256,int BlowAfterSensorMs=0,WindowsMediaFormat? WindowsMedia=null);
public sealed record WindowsMediaFormat(string Name,int WidthTenthsMm,int HeightTenthsMm) {
    public void Validate() {
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>64||Name.Any(char.IsControl)||
            WidthTenthsMm is <1 or >short.MaxValue||HeightTenthsMm is <1 or >short.MaxValue)
            throw new InvalidDataException("Некорректный формат носителя Windows.");
    }
    public override string ToString()=>$"{Name} · {WidthTenthsMm/10.0:0.#} × {HeightTenthsMm/10.0:0.#} мм";
}
public sealed record ArticleSelectionView(string ProductCode,bool Offline,DateTimeOffset CachedUtc);
public sealed record LabelPreviewImage(LabelPreviewInfo Info,byte[]? Png);
public sealed record PreviewPrinterChoice(MarkerId Id,string Name);
public static class LabelIdentity {
    public static string Hash(byte[] bytes)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    public static string UnitHash(UnitData unit)=>Hash(JsonSerializer.SerializeToUtf8Bytes(unit,WireJson.Options));
    public const int MaximumPngBytes=4*1024*1024;
}

public static class WireJson {
    public const int ApplicationSettingsVersion=3;
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };
}

