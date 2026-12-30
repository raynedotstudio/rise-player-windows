using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rise.App.Player.Extensions;

/// <summary>A preset the listener can choose, as the extension names it.</summary>
public sealed record VisualiserPreset(string Id, string Name);

// Forwards requests about how a visualiser looks to whichever loaded extension has visualisations.
// The request names and JSON shapes belong to that extension; this class only forwards them.
internal static class FrameRendererFacade
{
    internal static bool IsAvailable => ExtensionRegistry.Handles(VisualiserRequests.Menu);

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

    // Draws the preset with this id, or without one the preset that was chosen before. Returns false when there is none.
    internal static bool SelectPreset(string? id = null) =>
        Call(VisualiserRequests.SelectPreset, id is null ? new JsonObject() : new JsonObject { ["id"] = id }) is { ValueKind: JsonValueKind.Object };

    // Every preset there is, and the id of the chosen one.
    internal static (VisualiserPreset[] All, string? Chosen) Presets()
    {
        if (Call(VisualiserRequests.Menu, new JsonObject()) is not { ValueKind: JsonValueKind.Object } menu
            || !menu.TryGetProperty("presets", out var presets) || presets.ValueKind != JsonValueKind.Array)
            return ([], null);
        return ([.. presets.EnumerateArray().Select(preset => new VisualiserPreset(preset.GetProperty("id").GetString()!, preset.GetProperty("name").GetString()!))],
            menu.TryGetProperty("chosen", out var chosen) ? chosen.GetString() : null);
    }

    // Blocks for the result. The page's thread waits here, so none of the work may have to come back to that thread.
    private static JsonElement? Call(string request, JsonObject payload)
    {
        var asked = JsonSerializer.SerializeToElement(payload, AppJsonContext.Default.JsonObject);
        return Task.Run(() => ExtensionRegistry.InvokeFirst(request, asked)).GetAwaiter().GetResult();
    }
}
