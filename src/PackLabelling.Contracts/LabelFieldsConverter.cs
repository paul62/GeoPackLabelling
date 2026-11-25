using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PackLabelling.Contracts;

// Stable key order keeps the serialized frozen job identity unchanged across PC restarts/cultures.
public sealed class LabelFieldsConverter : JsonConverter<ImmutableSortedDictionary<string,string>> {
    public override ImmutableSortedDictionary<string,string> Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options) {
        using var document=JsonDocument.ParseValue(ref reader);return ParseObject(document.RootElement);
    }
    public override void Write(Utf8JsonWriter writer,ImmutableSortedDictionary<string,string> value,JsonSerializerOptions options) {
        writer.WriteStartObject();foreach(var pair in value.OrderBy(p=>p.Key,StringComparer.Ordinal))writer.WriteString(pair.Key,pair.Value);writer.WriteEndObject();
    }
    public static ImmutableSortedDictionary<string,string>? Parse(string? json) {
        if(string.IsNullOrWhiteSpace(json))return null;
        if(json.Length>65536)throw new JsonException("LabelFieldsJson exceeds 64 KB.");
        using var document=JsonDocument.Parse(json);var result=ParseObject(document.RootElement);return result.Count==0?null:result;
    }
    private static ImmutableSortedDictionary<string,string> ParseObject(JsonElement root) {
        if(root.ValueKind!=JsonValueKind.Object)throw new JsonException("LabelFields must be an object of strings.");
        var builder=ImmutableSortedDictionary.CreateBuilder<string,string>(StringComparer.Ordinal);
        foreach(var pair in root.EnumerateObject()) {
            if(builder.Count>=64 || pair.Name.Length is < 1 or > 100 || pair.Value.ValueKind!=JsonValueKind.String || builder.ContainsKey(pair.Name))
                throw new JsonException("Invalid or duplicate label field.");
            string value=pair.Value.GetString()!;if(value.Length>2048)throw new JsonException("Label field exceeds 2048 characters.");
            builder.Add(pair.Name,value);
        }
        return builder.ToImmutable();
    }
}
