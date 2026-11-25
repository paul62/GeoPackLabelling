using PackLabelling.Contracts;

namespace PackLabelling.Core;

// Partition by physical PLC so an active device cannot evict another device's failures.
public sealed class PlcTraceBuffer(IEnumerable<PlcOptions> devices, TimeProvider clock) {
    private const int CapacityPerDevice = 512;
    private readonly object _gate = new();
    private readonly Guid _session = Guid.NewGuid();
    private readonly Dictionary<string, Queue<PlcTraceEntry>> _entries = devices.ToDictionary(
        device => device.Id, _ => new Queue<PlcTraceEntry>(), StringComparer.Ordinal);
    private long _sequence;

    public long Add(PlcOptions device, PlcTraceDirection direction, string operation, string detail,
        ReadOnlySpan<byte> payload = default, long? requestSequence = null) {
        if (!_entries.TryGetValue(device.Id, out var queue)) return 0;
        var hex = payload.IsEmpty ? null : Convert.ToHexString(payload[..Math.Min(payload.Length, 512)]);
        lock (_gate) {
            long sequence = ++_sequence;
            if (queue.Count == CapacityPerDevice) queue.Dequeue();
            queue.Enqueue(new(sequence, clock.GetUtcNow(), device.Id, device.Role, direction, operation,
                detail[..Math.Min(detail.Length, 512)], hex, requestSequence));
            return sequence;
        }
    }

    public PlcTracePage Read(string? plcId, Guid? session, long after) {
        PlcTraceEntry[] entries;
        long cursor;
        lock (_gate) {
            cursor = _sequence;
            if (session != _session || after < 0 || after > cursor) after = 0;
            entries = _entries.Where(pair => plcId is null || pair.Key == plcId)
                .SelectMany(pair => pair.Value).Where(entry => entry.Sequence > after).ToArray();
        }
        // Bound each IPC reply even when all controllers are selected.
        return new(_session, cursor, entries.OrderBy(entry => entry.Sequence).TakeLast(512).ToArray());
    }
}
