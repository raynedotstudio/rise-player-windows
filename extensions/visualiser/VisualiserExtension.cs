using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Rise.Player.Extensions;

#if !RISE_BUILTIN_EXTENSION
[assembly: RiseExtension(typeof(Rise.Visualiser.VisualiserExtension))]
#endif

namespace Rise.Visualiser;

internal sealed record VisualiserPresetInfo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name);

internal sealed record VisualiserMenuInfo(
    [property: JsonPropertyName("presets")] VisualiserPresetInfo[] Presets,
    [property: JsonPropertyName("chosen")] string? Chosen);

internal sealed record VisualiserExtensionsFilter(
    [property: JsonPropertyName("extensions")] string[] Extensions);

internal sealed record VisualiserPathPayload(
    [property: JsonPropertyName("path")] string Path);

[JsonSerializable(typeof(VisualiserMenuInfo))]
[JsonSerializable(typeof(VisualiserExtensionsFilter))]
[JsonSerializable(typeof(VisualiserPathPayload))]
internal sealed partial class VisualiserJsonContext : JsonSerializerContext
{
}

// Visualiser requests. The player draws the frames; this extension chooses the colours and the preset.
public sealed class VisualiserExtension : IRiseExtension
{
    private VisualiserCore core = null!;

    public void Initialize(IExtensionHost host)
    {
        core = new VisualiserCore(host);

        host.Handle("visualiser.setTransparentBackground", payload =>
            ChangeAsync(new(TransparentBackground: ReadBool(payload, "transparent"))));

        host.Handle("visualiser.setUseAlbumArtColours", payload =>
            ChangeAsync(new(UsePalette: ReadBool(payload, "useAlbumArtColors"))));

        host.Handle("visualiser.setPalette", payload => ChangeAsync(new(Palette: ReadPalette(payload))));

        host.Handle("visualiser.setPaletteFromSource", payload =>
            ChangeAsync(new(Palette: core.PaletteOf(ReadString(payload, "source"), ReadStrings(payload, "customColours")))));

        host.Handle("visualiser.setPaletteFromAlbumArt", payload => ChangeAsync(new(Palette: core.PaletteOfCover(ReadString(payload, "albumArt")))));

        host.Handle("visualiser.setCustomPreset", payload => ChangeAsync(new(Preset: ReadNullableString(payload, "path") ?? "")));

        // The presets to choose from, and which one is chosen. The player builds its menu and its settings from this.
        host.Handle("visualiser.menu", _ =>
        {
            var (all, chosen) = core.Presets();
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new VisualiserMenuInfo(
                [.. all.Select(preset => new VisualiserPresetInfo(preset.Id, preset.Name))], chosen?.Id),
                VisualiserJsonContext.Default.VisualiserMenuInfo));
        });

        // Asks the player to pick a Milkdrop (.milk) or AVS (.avs) preset, keeps it, and returns its path (or null if cancelled).
        host.Handle("visualiser.addPreset", async _ =>
        {
            var picked = await host.Request("host.pickFilePath", JsonSerializer.SerializeToElement(new VisualiserExtensionsFilter([".milk", ".avs"]), VisualiserJsonContext.Default.VisualiserExtensionsFilter));
            if (picked is not { ValueKind: JsonValueKind.String } source) return null;
            var stored = core.Import(source.GetString() ?? "");
            if (stored == null) return null;
            await core.ChangeAsync(new(Preset: stored.Path, Reload: true));
            return JsonSerializer.SerializeToElement(new VisualiserPathPayload(stored.Path), VisualiserJsonContext.Default.VisualiserPathPayload);
        });

        // Draws the preset with the given id from now on, or the one chosen before when there is no id. Returns its path, or null if there is none.
        host.Handle("visualiser.selectPreset", async payload =>
        {
            var chosen = ReadNullableString(payload, "id") is { } id ? core.Choose(id) : core.Presets().Chosen;
            await core.ChangeAsync(new(Preset: chosen?.Path ?? "")).ConfigureAwait(false);
            return chosen == null ? null : JsonSerializer.SerializeToElement(new VisualiserPathPayload(chosen.Path), VisualiserJsonContext.Default.VisualiserPathPayload);
        });
    }

    // The player waits for some of these on its own thread, so nothing here may need that thread.
    private async Task<JsonElement?> ChangeAsync(VisualiserChanges changes)
    {
        await core.ChangeAsync(changes).ConfigureAwait(false);
        return null;
    }

    private static string ReadString(JsonElement? payload, string name) =>
        ReadNullableString(payload, name) ?? "";

    private static string? ReadNullableString(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ReadBool(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.GetBoolean();

    private static JsonNode ReadStrings(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? JsonNode.Parse(array.GetRawText())!
            : new JsonArray();

    private static uint[] ReadPalette(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty("palette", out var array) || array.ValueKind != JsonValueKind.Array) return [];
        var palette = new List<uint>();
        foreach (var item in array.EnumerateArray())
            palette.Add((uint)(Part(item, "r") << 16 | Part(item, "g") << 8 | Part(item, "b")));
        return [.. palette];

        static byte Part(JsonElement colour, string name) => (byte)colour.GetProperty(name).GetInt32();
    }
}
