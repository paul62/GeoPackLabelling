using System.Buffers.Binary;
using System.Text.Json;

namespace PackLabelling.Contracts;

public static class PipeWire {
    // PNG is fetched on demand, never embedded in the 250 ms status poll.
    public const int MaximumFrame = 8 * 1024 * 1024;
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken ct) {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, WireJson.Options);
        if (data.Length > MaximumFrame) throw new InvalidDataException("IPC frame too large.");
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, data.Length);
        await stream.WriteAsync(prefix, ct);
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct) {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, ct);
        int count = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (count <= 0 || count > MaximumFrame) throw new InvalidDataException("Invalid IPC frame length.");
        byte[] data = new byte[count];
        await stream.ReadExactlyAsync(data, ct);
        return JsonSerializer.Deserialize<T>(data, WireJson.Options) ?? throw new InvalidDataException("Empty IPC frame.");
    }
}
