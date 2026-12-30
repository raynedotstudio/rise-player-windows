using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rise.Lyrics;

/// <summary>What the panel sends and is sent. Compiled in, as working out a type's JSON while running takes time and memory.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(LyricRowKindConverter)])]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(Song))]
[JsonSerializable(typeof(LyricsSheet))]
[JsonSerializable(typeof(OwnLyrics))]
[JsonSerializable(typeof(LyricsSettings))]
[JsonSerializable(typeof(LyricsSettingsChange))]
[JsonSerializable(typeof(SongPeople))]
internal sealed partial class LyricsJson : JsonSerializerContext
{
    internal static JsonElement Element(JsonObject value) => JsonSerializer.SerializeToElement(value, Default.JsonObject);
}

internal sealed class LyricRowKindConverter() : JsonStringEnumConverter<LyricRowKind>(JsonNamingPolicy.CamelCase);
