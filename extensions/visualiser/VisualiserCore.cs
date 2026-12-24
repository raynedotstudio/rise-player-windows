using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Visualiser;

/// <summary>What to change about how frames are drawn. What is null stays.</summary>
internal sealed record VisualiserChanges(
    bool? TransparentBackground = null,
    bool? UsePalette = null,
    uint[]? Palette = null,
    string? Preset = null,
    bool? Reload = null);

internal sealed record PaletteOfAccent(uint Colour);

internal sealed record PaletteOfText(IReadOnlyList<string> Colours);

internal sealed record PaletteOfPicture(int[] Pixels, int Width, int Height);

internal sealed record CoreCall<T>(string Method, T Args);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(VisualiserChanges))]
[JsonSerializable(typeof(CoreCall<PaletteOfAccent>))]
[JsonSerializable(typeof(CoreCall<PaletteOfText>))]
[JsonSerializable(typeof(CoreCall<PaletteOfPicture>))]
[JsonSerializable(typeof(uint[]))]
internal sealed partial class VisualiserCoreJson : JsonSerializerContext
{
}

/// <summary>
/// The drawing the player shares with its macOS and Linux versions (<c>native/rise-core/src/visualiser</c>). Palettes are
/// lists of <c>0xRRGGBB</c>, and empty when there is none.
/// </summary>
internal sealed class VisualiserCore(IExtensionHost host)
{
    /// <summary>The size of every frame it draws.</summary>
    internal const int Width = 640;
    internal const int Height = 360;

    /// <summary>Whether an effect is drawn from the sound. The player shows the cover by itself.</summary>
    internal static bool Draws(string effect) => effect is not ("" or "AlbumArt");

    /// <summary>Draws a frame between the buffers the player names in its request. Gives how many bytes were drawn.</summary>
    internal Task<JsonElement?> DrawAsync(JsonElement? request) => host.Request("core.visualiser.draw", request);

    internal Task ChangeAsync(VisualiserChanges changes) =>
        host.Request("core.visualiser.change", JsonSerializer.SerializeToElement(changes, VisualiserCoreJson.Default.VisualiserChanges));

    /// <summary>Shades of one colour.</summary>
    internal Task<uint[]> PaletteOfAccentAsync(uint colour) => PaletteAsync(JsonSerializer.SerializeToElement(
        new CoreCall<PaletteOfAccent>("visualiser.accentPalette", new(colour)), VisualiserCoreJson.Default.CoreCallPaletteOfAccent));

    /// <summary>The colours in text such as <c>#RRGGBB</c>. What is no colour is passed over.</summary>
    internal Task<uint[]> PaletteOfTextAsync(IReadOnlyList<string> colours) => PaletteAsync(JsonSerializer.SerializeToElement(
        new CoreCall<PaletteOfText>("visualiser.textPalette", new(colours)), VisualiserCoreJson.Default.CoreCallPaletteOfText));

    /// <summary>The main colours of a small BGRA picture, the most common first.</summary>
    internal Task<uint[]> PaletteOfPictureAsync(byte[] pixels, int width, int height) => PaletteAsync(JsonSerializer.SerializeToElement(
        new CoreCall<PaletteOfPicture>("visualiser.picturePalette", new([.. pixels.Select(part => (int)part)], width, height)),
        VisualiserCoreJson.Default.CoreCallPaletteOfPicture));

    private async Task<uint[]> PaletteAsync(JsonElement call) =>
        await host.Request("core.call", call).ConfigureAwait(false) is { ValueKind: JsonValueKind.Array } palette
            ? palette.Deserialize(VisualiserCoreJson.Default.UInt32Array) ?? []
            : [];
}
