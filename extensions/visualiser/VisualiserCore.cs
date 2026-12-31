using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Visualiser;

/// <summary>A preset to choose. The id is the file's name, which stays the same between starts.</summary>
internal sealed record Preset(string Id, string Name, string Path);

/// <summary>The presets there are, by name, and the one that is drawn. That is null when there are none.</summary>
internal sealed record PresetList(Preset[] Presets, Preset? Chosen);

/// <summary>What to change about how frames are drawn. What is null stays.</summary>
/// <param name="Palette">The colours as <c>0xRRGGBB</c>. With none the effect has its own.</param>
internal sealed record VisualiserChanges(
    bool? TransparentBackground = null,
    bool? UsePalette = null,
    uint[]? Palette = null,
    string? Preset = null,
    bool? Reload = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(Preset))]
[JsonSerializable(typeof(PresetList))]
[JsonSerializable(typeof(VisualiserChanges))]
[JsonSerializable(typeof(uint[]))]
internal sealed partial class VisualiserCoreJson : JsonSerializerContext
{
}

/// <summary>
/// The colours and the listener's presets, which the player shares with its macOS and Linux versions
/// (<c>rise-player-core/rise-core/src/visualiser</c>).
/// </summary>
internal sealed class VisualiserCore(IExtensionHost host)
{
    private static readonly VisualiserCoreJson Json = VisualiserCoreJson.Default;

    private readonly Func<string, JsonElement, string, JsonElement?> now =
        host.Take("core.now") as Func<string, JsonElement, string, JsonElement?> ?? throw new InvalidOperationException("The player is too old for this extension.");

    internal Task ChangeAsync(VisualiserChanges changes) =>
        host.Request("core.visualiser.change", JsonSerializer.SerializeToElement(changes, Json.VisualiserChanges));

    internal uint[] PaletteOf(string source, JsonNode customColours) => source switch
    {
        "SystemAccent" => Palette("visualiser.accentPalette", []),
        "Custom" => Palette("visualiser.textPalette", new() { ["colours"] = customColours }),
        _ => [],
    };

    /// <param name="cover">The picture's file, as base64.</param>
    internal uint[] PaletteOfCover(string cover) => Palette("visualiser.coverPalette", new() { ["cover"] = cover });

    internal PresetList Presets() => Ask("visualiser.presets", Places(), Json.PresetList)!;

    /// <summary>Chooses a preset by its id. Null when it is not there.</summary>
    internal Preset? Choose(string id) => Ask("visualiser.choosePreset", Places("id", id), Json.Preset);

    /// <summary>Copies a file to the presets and chooses it. Null when it is no preset.</summary>
    internal Preset? Import(string path) => Ask("visualiser.importPreset", Places("path", path), Json.Preset);

    private JsonObject Places() => new()
    {
        ["data"] = host.DataFolder,
        ["program"] = Path.GetDirectoryName(typeof(VisualiserCore).Assembly.Location) ?? "",
    };

    private JsonObject Places(string name, string value)
    {
        var places = Places();
        places[name] = value;
        return places;
    }

    private uint[] Palette(string method, JsonObject args) => Ask(method, args, Json.UInt32Array) ?? [];

    private T? Ask<T>(string method, JsonObject args, JsonTypeInfo<T> type) where T : class =>
        now(method, JsonSerializer.SerializeToElement(args, Json.JsonObject), "")?.Deserialize(type);
}
