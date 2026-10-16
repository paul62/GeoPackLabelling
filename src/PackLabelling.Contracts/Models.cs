using System.Text.Json;
using System.Text.Json.Serialization;

namespace PackLabelling.Contracts;

public enum MarkerId { Roll, PalletSide1, PalletSide2 }
public enum UnitKind { Roll, Pallet }
public enum PlcRole { RollLine, PalletLine, RollApplicator, PalletSide1Applicator, PalletSide2Applicator }
public enum JobStage { Queued, Sending, Sent, Printed, Applied, Failed, Uncertain }
public enum RequestStage { Queued, Running, Completed, Faulted, Uncertain }
public enum CommandKind { Snapshot, Start, Pause, Print, Apply, Reset, SelectProduct, Preview }
public enum PlcCommandCode : byte { AnnouncePrint = 1, Apply = 2, Reset = 3, Complete = 4, Reject = 5 }
public enum PlcExecutionState { NoConnection, AwaitingHeartbeat, Running, Stopped, HeartbeatLost }

public sealed record ProductData(string Code, string Name, string Batch, DateOnly BatchDate);
public sealed record UnitData(UnitKind Kind, string Number, ProductData Product, decimal LengthMetres, int RollCount) {
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LabelFieldsConverter))]
    public System.Collections.Immutable.ImmutableSortedDictionary<string,string>? LabelFields {get;init;}
}
public sealed record JournalEntry(long Id, DateTimeOffset Time, string Zone, string Message, string State);
public sealed record PrintHistoryRow(Guid Id,DateTimeOffset Time,MarkerId Marker,string UnitNumber,JobStage Stage,bool? Synchronized=null);
public sealed record DatabaseSyncView(bool RemoteConnected,long PendingRecords,DateTimeOffset? LastSynchronizedUtc,string? Error);
public sealed record MarkerView(MarkerId Id, string Title, string Side, string Phase, string Printer, string Applicator,
    bool Busy, bool CanApply, string? Error);
public sealed record PlcView(string Id, PlcRole Role, bool Connected, DateTimeOffset LastSeen, string? Error,
    PlcExecutionState Execution=PlcExecutionState.NoConnection, uint? Heartbeat=null, uint? RunEpoch=null, long Generation=0) {
    public bool CanCommand => Connected && Execution==PlcExecutionState.Running;
}
public sealed record UiSnapshot(long Revision, bool Simulation, bool Running, bool DatabaseConnected,
    ProductData Product, UnitData? Roll, UnitData? Pallet, MarkerView[] Markers, PlcView[] Plcs, JournalEntry[] Journal,PrintHistoryRow[] History,
    DatabaseSyncView? Databases=null);
public sealed record UiRequest(Guid Id, CommandKind Kind, MarkerId? Marker = null, string? ProductCode = null);
public sealed record UiReply(Guid Id, bool Accepted, string Message, UiSnapshot Snapshot, LabelPreviewData? Preview=null);
public sealed record LabelPreviewData(MarkerId Marker, string UnitNumber, byte[] Png, int Width, int Height, int Dpi, int Rotation, string[] Warnings);

public static class WireJson {
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };
}
