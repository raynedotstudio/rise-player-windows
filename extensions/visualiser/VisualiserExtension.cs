using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Rise.Player.Extensions;

#if !RISE_BUILTIN_EXTENSION
[assembly: RiseExtension(typeof(Rise.Visualiser.VisualiserExtension))]
#endif

namespace Rise.Visualiser;

internal sealed record VisualiserOutputSize(
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height);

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

[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(VisualiserOutputSize))]
[JsonSerializable(typeof(VisualiserMenuInfo))]
[JsonSerializable(typeof(VisualiserExtensionsFilter))]
[JsonSerializable(typeof(VisualiserPathPayload))]
internal sealed partial class VisualiserJsonContext : JsonSerializerContext
{
}

// Visualiser requests. The player's core draws the frames; this extension chooses the colours and keeps the presets.
// Frame pixels never go through JSON: the player passes the addresses of its pinned frame buffers.
public sealed class VisualiserExtension : IRiseExtension
{
    private VisualiserCore core = null!;
    private VisualiserPalette palettes = null!;
    private PresetStore presets = null!;
    private int paletteRequest;

    public void Initialize(IExtensionHost host)
    {
        core = new VisualiserCore(host);
        palettes = new VisualiserPalette(core);
        presets = new PresetStore(host.DataFolder);

        host.Handle("visualiser.usesFrequencyData", payload =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(VisualiserCore.Draws(ReadString(payload, "effectId")), VisualiserJsonContext.Default.Boolean)));

        host.Handle("visualiser.outputSize", _ =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new VisualiserOutputSize(VisualiserCore.Width, VisualiserCore.Height), VisualiserJsonContext.Default.VisualiserOutputSize)));

        host.Handle("visualiser.draw", core.DrawAsync);

        host.Handle("visualiser.setTransparentBackground", payload =>
            ChangeAsync(new(TransparentBackground: ReadBool(payload, "transparent"))));

        host.Handle("visualiser.setUseAlbumArtColours", payload =>
            ChangeAsync(new(UsePalette: ReadBool(payload, "useAlbumArtColors"))));

        host.Handle("visualiser.setPalette", payload => SetPaletteAsync(Task.FromResult(ReadPalette(payload))));

        host.Handle("visualiser.setPaletteFromSource", payload =>
            SetPaletteAsync(palettes.FromSourceAsync(ReadString(payload, "source"), ReadStrings(payload, "customColours"))));

        host.Handle("visualiser.setPaletteFromAlbumArt", payload => SetPaletteAsync(palettes.FromCoverAsync(ReadBytes(payload, "albumArt"))));

        host.Handle("visualiser.setCustomPreset", payload => ChangeAsync(new(Preset: ReadNullableString(payload, "path") ?? "")));

        // The presets to choose from, and which one is chosen. The player builds its menu and its settings from this.
        host.Handle("visualiser.menu", _ =>
        {
            var all = presets.All();
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new VisualiserMenuInfo(
                [.. all.Select(preset => new VisualiserPresetInfo(preset.Id, preset.Name))], presets.Chosen(all)?.Id),
                VisualiserJsonContext.Default.VisualiserMenuInfo));
        });

        // Asks the player to pick a Milkdrop (.milk) or AVS (.avs) preset, keeps it, and returns its path (or null if cancelled).
        host.Handle("visualiser.addPreset", async _ =>
        {
            var picked = await host.Request("host.pickFilePath", JsonSerializer.SerializeToElement(new VisualiserExtensionsFilter([".milk", ".avs"]), VisualiserJsonContext.Default.VisualiserExtensionsFilter));
            if (picked is not { ValueKind: JsonValueKind.String } source) return null;
            var stored = presets.Import(source.GetString() ?? "");
            if (stored == null) return null;
            await core.ChangeAsync(new(Preset: stored.Path, Reload: true));
            return JsonSerializer.SerializeToElement(new VisualiserPathPayload(stored.Path), VisualiserJsonContext.Default.VisualiserPathPayload);
        });

        // Draws the preset with the given id from now on, or the one chosen before when there is no id. Returns its path, or null if there is none.
        host.Handle("visualiser.selectPreset", async payload =>
        {
            var chosen = ReadNullableString(payload, "id") is { } id ? presets.Choose(id) : presets.Chosen(presets.All());
            await core.ChangeAsync(new(Preset: chosen?.Path ?? "")).ConfigureAwait(false);
            return chosen == null ? null : JsonSerializer.SerializeToElement(new VisualiserPathPayload(chosen.Path), VisualiserJsonContext.Default.VisualiserPathPayload);
        });
    }

    // Finding the colours of a large cover is slow, so a skipped track's palette can arrive after the next track's.
    // Only the latest request counts.
    private async Task<JsonElement?> SetPaletteAsync(Task<uint[]> finding)
    {
        var request = Interlocked.Increment(ref paletteRequest);
        var palette = await finding.ConfigureAwait(false);
        if (request == Volatile.Read(ref paletteRequest)) await core.ChangeAsync(new(Palette: palette)).ConfigureAwait(false);
        return null;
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

    private static IReadOnlyList<string> ReadStrings(JsonElement? payload, string name)
    {
        var list = new List<string>();
        if (payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var item in array.EnumerateArray()) list.Add(item.GetString() ?? "");
        return list;
    }

    private static byte[]? ReadBytes(JsonElement? payload, string name)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        return Convert.FromBase64String(value.GetString() ?? "");
    }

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
