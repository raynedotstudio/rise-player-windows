using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Something the listener can change about a visualiser, in percent.</summary>
/// <param name="Key">Its name in <c>Tweaks</c> in <c>native/rise-visual</c>.</param>
internal sealed record VisualiserTweak(string Key, int Least, int Most, int Step, int Usual)
{
    internal string Name => Strings.Get($"Visualiser_Tweak_{Key}");

    internal string Hint => Strings.Get($"Visualiser_Tweak_{Key}_Hint");
}

/// <summary>What the listener changed about each visualiser. Only what differs from usual is kept.</summary>
internal static class VisualiserTweaks
{
    /// <summary>The preset that is a program of its own, and not a file in the folder of presets.</summary>
    internal const string Magnetosphere = "Magnetosphere";

    /// <summary>How many styles that one has. They have no names.</summary>
    internal const int Styles = 20;

    private const string StyleKey = "style";

    private static readonly VisualiserTweak Sensitivity = new("sensitivity", 25, 200, 5, 100);
    private static readonly VisualiserTweak Speed = new("speed", 25, 200, 5, 100);
    private static readonly VisualiserTweak Brightness = new("brightness", 20, 100, 5, 100);

    /// <summary>What can be changed about a visualiser, which depends on what draws it.</summary>
    internal static IReadOnlyList<VisualiserTweak> For(string id)
    {
        if (id == Magnetosphere) return [Sensitivity, Brightness];
        // Pictures and videos, which are shown as they are.
        if (id is nameof(AudioVisualisation.ArtistImages) or nameof(AudioVisualisation.SpotifyCanvas)) return [];
        return Path.GetExtension(id).ToLowerInvariant() switch
        {
            ".milk" => [Sensitivity, Speed, Brightness, new("zoom", -100, 100, 5, 0), new("turn", -100, 100, 5, 0), new("warp", 0, 300, 10, 100)],
            ".avs" => [Sensitivity, Speed, Brightness, new("detail", 50, 200, 25, 100)],
            _ => [Sensitivity, Speed, Brightness],
        };
    }

    /// <summary>What was changed about a visualiser, to be sent to it.</summary>
    internal static JsonObject Of(string id) => All()[id] is JsonObject changed ? (JsonObject)changed.DeepClone() : [];

    internal static int Get(string id, VisualiserTweak tweak) =>
        All()[id] is JsonObject changed && changed[tweak.Key] is JsonValue value && value.TryGetValue(out int number)
            ? Math.Clamp(number, tweak.Least, tweak.Most)
            : tweak.Usual;

    internal static void Set(string id, VisualiserTweak tweak, int value) => Change(id, tweak.Key, value == tweak.Usual ? null : value);

    private static void Change(string id, string key, int? value)
    {
        var all = All();
        var changed = all[id] as JsonObject ?? [];
        if (value is { } number) changed[key] = number;
        else changed.Remove(key);
        all.Remove(id);
        if (changed.Count > 0) all[id] = changed;
        Save(all);
    }

    /// <summary>Which of its styles Magnetosphere is to stay with. Null is another with each song.</summary>
    internal static int? Style
    {
        get => All()[Magnetosphere] is JsonObject changed && changed[StyleKey] is JsonValue value && value.TryGetValue(out int style) ? style : null;
        set => Change(Magnetosphere, StyleKey, value);
    }

    internal static void Reset(string id)
    {
        var all = All();
        if (all.Remove(id)) Save(all);
    }

    private static void Save(JsonObject all) => PlayerSettingsStore.Instance.VisualiserTweaks = all.Count > 0 ? all.ToJsonString() : "";

    private static JsonObject All()
    {
        try { return JsonNode.Parse(PlayerSettingsStore.Instance.VisualiserTweaks) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }
}
