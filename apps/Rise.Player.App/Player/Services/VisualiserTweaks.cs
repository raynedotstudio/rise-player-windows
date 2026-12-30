namespace Rise.App.Player.Services;

/// <summary>What the listener changed about each visualiser. The core has the rules; the settings keep it as text.</summary>
internal static class VisualiserTweaks
{
    /// <summary>The preset that is a program of its own, and not a file in the folder of presets.</summary>
    internal const string Magnetosphere = "Magnetosphere";

    private const string StyleKey = "style";

    private static string Kept
    {
        get => PlayerSettingsStore.Instance.VisualiserTweaks;
        set => PlayerSettingsStore.Instance.VisualiserTweaks = value;
    }

    internal static VisualiserTuning Of(string id) => VisualiserTuning.Of(id, Kept);

    internal static void Set(string id, VisualiserTweak tweak, int value) => Kept = VisualiserTuning.Changing(Kept, id, tweak.Key, value);

    /// <summary>Which of its styles Magnetosphere is to stay with. Null is another with each song.</summary>
    internal static int? Style
    {
        get => VisualiserTuning.Style(Kept);
        set => Kept = VisualiserTuning.Changing(Kept, Magnetosphere, StyleKey, value);
    }

    internal static void Reset(string id) => Kept = VisualiserTuning.Without(Kept, id);
}
