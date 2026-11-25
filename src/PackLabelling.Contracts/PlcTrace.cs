namespace PackLabelling.Contracts;

public enum PlcTraceDirection { Tx, Rx, Error }

public sealed record PlcTraceEntry(long Sequence, DateTimeOffset Time, string PlcId, PlcRole Role,
    PlcTraceDirection Direction, string Operation, string Detail, string? Hex = null, long? RequestSequence = null);

public sealed record PlcTracePage(Guid Session, long Cursor, PlcTraceEntry[] Entries);
