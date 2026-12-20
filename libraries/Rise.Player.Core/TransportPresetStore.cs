using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

public sealed record TransportPreset(string Name, string Layout);

// Named now-playing bar layouts. Pure list operations, plus the JSON form stored in the settings.
public static class TransportPresetStore
{
    public static IReadOnlyList<TransportPreset> With(IEnumerable<TransportPreset> presets, string name, string layout)
    {
        var kept = presets.Where(preset => preset.Name != name).ToList();
        kept.Add(new TransportPreset(name, layout));
        return kept;
    }

    public static IReadOnlyList<TransportPreset> Without(IEnumerable<TransportPreset> presets, string name) =>
        presets.Where(preset => preset.Name != name).ToList();

    public static string Serialize(IEnumerable<TransportPreset> presets) =>
        JsonSerializer.Serialize(presets, CoreJsonContext.Default.IEnumerableTransportPreset);

    // Damaged text gives an empty list rather than an error, so a bad setting never blocks the player.
    public static IReadOnlyList<TransportPreset> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<TransportPreset>();
        try
        {
            return JsonSerializer.Deserialize(json, CoreJsonContext.Default.ListTransportPreset)?
                .Where(preset => !string.IsNullOrWhiteSpace(preset.Name) && preset.Layout is not null)
                .ToList() ?? new List<TransportPreset>();
        }
        catch (JsonException)
        {
            return Array.Empty<TransportPreset>();
        }
    }
}
