using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rise.App.Player.Extensions;

// Forwards per-frame and palette requests to whichever loaded extension renders visualisations.
// The request names and JSON shapes belong to that extension; this class only forwards them.
internal static class FrameRendererFacade
{
    internal static bool IsAvailable => ExtensionRegistry.Handles(VisualiserRequests.Draw);

    internal static bool UsesFrequencyData(string effectId) =>
        Call(VisualiserRequests.UsesFrequencyData, new JsonObject { ["effectId"] = effectId }) is { ValueKind: JsonValueKind.True };

    internal static int OutputWidth => OutputSize("width");

    internal static int OutputHeight => OutputSize("height");

    // Renders one frame. The buffers are passed by address so no frame data is serialised.
    // The caller must keep both buffers pinned until this returns.
    internal static int Draw(string effectId, IntPtr frequencyImage, int frequencyLength, IntPtr output, int outputLength, int width, int height, int stride)
    {
        var request = new JsonObject
        {
            ["effectId"] = effectId,
            ["frequencyAddress"] = frequencyImage.ToInt64(),
            ["frequencyLength"] = frequencyLength,
            ["outputAddress"] = output.ToInt64(),
            ["outputLength"] = outputLength,
            ["width"] = width,
            ["height"] = height,
            ["stride"] = stride,
        };
        return Call(VisualiserRequests.Draw, request) is { ValueKind: JsonValueKind.Number } length ? length.GetInt32() : 0;
    }

    internal static void SetTransparentBackground(bool transparent) =>
        Call(VisualiserRequests.SetTransparentBackground, new JsonObject { ["transparent"] = transparent });

    internal static void SetUseAlbumArtColours(bool useAlbumArtColours) =>
        Call(VisualiserRequests.SetUseAlbumArtColours, new JsonObject { ["useAlbumArtColors"] = useAlbumArtColours });

    internal static void SetPaletteFromSource(string source, IReadOnlyList<string> customColours) =>
        Call(VisualiserRequests.SetPaletteFromSource, new JsonObject
        {
            ["source"] = source,
            ["customColours"] = new JsonArray(customColours.Select(c => (JsonNode)c).ToArray()),
        });

    internal static Task SetPaletteFromAlbumArtAsync(byte[]? albumArt) =>
        ExtensionRegistry.InvokeFirst(VisualiserRequests.SetPaletteFromAlbumArt, JsonSerializer.SerializeToElement(new JsonObject
        {
            ["albumArt"] = albumArt == null ? null : Convert.ToBase64String(albumArt),
        }, AppJsonContext.Default.JsonObject));

    // Applies the stored custom preset to the renderer. Returns false when there is none.
    internal static bool SelectPreset() =>
        Call(VisualiserRequests.SelectPreset, new JsonObject()) is { ValueKind: JsonValueKind.Object };

    // The stored preset's name and extension, or null when none is imported.
    internal static (string Name, string Extension)? PresetInfo()
    {
        if (Call(VisualiserRequests.Menu, new JsonObject()) is not { ValueKind: JsonValueKind.Object } menu) return null;
        if (!menu.TryGetProperty("presetName", out var name) || name.ValueKind != JsonValueKind.String) return null;
        var extension = menu.TryGetProperty("presetExtension", out var ext) ? ext.GetString() ?? "" : "";
        return (name.GetString()!, extension);
    }

    // Shows the picker and imports a preset. Async so the UI thread stays free to show the picker.
    internal static async Task<bool> AddPresetAsync() =>
        await ExtensionRegistry.InvokeFirst(VisualiserRequests.AddPreset, JsonSerializer.SerializeToElement(new JsonObject(), AppJsonContext.Default.JsonObject)) is { ValueKind: JsonValueKind.Object };

    private static int OutputSize(string property) =>
        Call(VisualiserRequests.OutputSize, new JsonObject()) is { ValueKind: JsonValueKind.Object } size && size.TryGetProperty(property, out var value)
            ? value.GetInt32()
            : 0;

    // Runs on the caller's thread and blocks for the result. The per-frame draw path depends on that.
    private static JsonElement? Call(string request, JsonObject payload) =>
        ExtensionRegistry.InvokeFirst(request, JsonSerializer.SerializeToElement(payload, AppJsonContext.Default.JsonObject)).GetAwaiter().GetResult();
}
