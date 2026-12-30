using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rise.Lyrics;

/// <summary>What the panel sends and is sent. Compiled in, as working out a type's JSON while running takes time and memory.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(LyricRowKindConverter)])]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(IReadOnlyList<SystemFonts.WeightOption>))]
[JsonSerializable(typeof(Song))]
[JsonSerializable(typeof(LyricsSheet))]
[JsonSerializable(typeof(SongPeople))]
internal sealed partial class LyricsJson : JsonSerializerContext
{
    internal static JsonElement Element(JsonObject value) => JsonSerializer.SerializeToElement(value, Default.JsonObject);

    internal static JsonNode? Node(IReadOnlyList<string> values) => JsonSerializer.SerializeToNode(values, Default.IReadOnlyListString);
}

internal sealed class LyricRowKindConverter() : JsonStringEnumConverter<LyricRowKind>(JsonNamingPolicy.CamelCase);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LyricsSettings))]
internal sealed partial class LyricsSettingsJson : JsonSerializerContext;
