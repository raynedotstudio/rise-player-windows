using System.Text.Json.Serialization;

namespace Rise.App.Player.Extensions;

// Describes a .rmpx package. Stored as manifest.json at the root of the archive.
public sealed class ExtensionManifest
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("apiVersion")] public int ApiVersion { get; set; }
    [JsonPropertyName("entry")] public string Entry { get; set; } = "";
    [JsonPropertyName("provider")] public string Provider { get; set; } = "";

    // "dotnet" (the default) or "native": a library exporting rise_extension_entry, loadable on every platform.
    [JsonPropertyName("runtime")] public string Runtime { get; set; } = "dotnet";

    // Segoe Fluent Icons glyph as a hex code point, e.g. "E8D6". Used when the package has no icon.png.
    [JsonPropertyName("glyph")] public string Glyph { get; set; } = "";

    // Converts a hex code point such as "E8D6" to the character FontIcon needs. Returns null if it is not valid.
    public static string? ToGlyph(string? hex) => Rise.Library.Native.RiseExtensions.Glyph(hex);
}
