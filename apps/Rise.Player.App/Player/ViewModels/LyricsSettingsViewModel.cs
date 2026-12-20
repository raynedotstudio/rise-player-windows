using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Extensions;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rise.App.Player;

// The lyrics settings the lyrics extension stores. The player reads and writes them through the extension's requests only.
public sealed partial class LyricsSettingsViewModel : ObservableObject
{
    public sealed record FontInfo(IReadOnlyList<string> Families, IReadOnlyList<string> Weights);

    private bool isLoading;

    [ObservableProperty]
    public partial bool IsInternetFallbackEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsInternetUntimedEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsUnisonEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsLrcmuxEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsLrclibEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsEmbedEnabled { get; set; }

    [ObservableProperty]
    public partial string FontFamily { get; set; } = "";

    [ObservableProperty]
    public partial double FontSize { get; set; } = 24;

    [ObservableProperty]
    public partial string FontWeight { get; set; } = "Bold";

    [ObservableProperty]
    public partial double LineSpacing { get; set; } = 6;

    [ObservableProperty]
    public partial bool IsWordSyncEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsFadeInactiveEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool IsShowCreditsEnabled { get; set; } = true;

    public int TextAlignmentIndex
    {
        get => TextAlignment switch { "Center" => 1, "Right" => 2, _ => 0 };
        set => TextAlignment = value switch { 1 => "Center", 2 => "Right", _ => "Left" };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextAlignmentIndex))]
    public partial string TextAlignment { get; set; } = "Left";

    [ObservableProperty]
    public partial double SyncOffsetMs { get; set; }

    public bool IsExtensionLoaded => ExtensionRegistry.Handles(LyricsSettingsRequests.Get);

    // Reads the stored values. Changing a property while loading does not write them back.
    public async Task LoadAsync()
    {
        if (!IsExtensionLoaded) return;
        var element = await ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Get);
        if (element is not { } values) return;

        isLoading = true;
        try
        {
            IsInternetFallbackEnabled = ReadBool(values, "internetFallback");
            IsInternetUntimedEnabled = ReadBool(values, "internetUntimed", fallback: true);
            IsUnisonEnabled = ReadBool(values, "unison");
            IsLrcmuxEnabled = ReadBool(values, "lrcmux", fallback: true);
            IsLrclibEnabled = ReadBool(values, "lrclib");
            IsEmbedEnabled = ReadBool(values, "embed");
            FontFamily = ReadString(values, "fontFamily", "");
            FontSize = ReadNumber(values, "fontSize", 24);
            FontWeight = ReadString(values, "fontWeight", "Bold");
            LineSpacing = ReadNumber(values, "lineSpacing", 6);
            IsWordSyncEnabled = ReadBool(values, "wordSync", fallback: true);
            IsFadeInactiveEnabled = ReadBool(values, "fadeInactiveLines", fallback: true);
            IsShowCreditsEnabled = ReadBool(values, "showCredits", fallback: true);
            TextAlignment = ReadString(values, "textAlignment", "Left");
            SyncOffsetMs = ReadNumber(values, "syncOffsetMs", 0);
        }
        finally
        {
            isLoading = false;
        }
    }

    public async Task<FontInfo> LoadFontsAsync(string? family = null)
    {
        var families = new List<string>();
        var weights = new List<string>();
        if (!ExtensionRegistry.Handles(LyricsSettingsRequests.Fonts))
            return new FontInfo(families, weights);

        JsonElement? payload = family == null ? null : JsonSerializer.SerializeToElement(new FamilyPayload(family), AppJsonContext.Default.FamilyPayload);
        var result = await ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Fonts, payload);
        if (result is not { } info) return new FontInfo(families, weights);

        if (info.TryGetProperty("families", out var famEl) && famEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in famEl.EnumerateArray())
            {
                if (entry.GetString() is { Length: > 0 } name) families.Add(name);
            }
        }

        if (info.TryGetProperty("weights", out var weightEl) && weightEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in weightEl.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("name", out var nameEl) &&
                    nameEl.GetString() is { Length: > 0 } weightName)
                {
                    weights.Add(weightName);
                }
            }
        }

        return new FontInfo(families, weights);
    }

    public async Task ResetAsync()
    {
        if (!IsExtensionLoaded) return;
        await ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Reset);
        await LoadAsync();
    }

    partial void OnIsInternetFallbackEnabledChanged(bool value) => Save("internetFallback", value);

    partial void OnIsInternetUntimedEnabledChanged(bool value) => Save("internetUntimed", value);

    partial void OnIsUnisonEnabledChanged(bool value) => Save("unison", value);

    partial void OnIsLrcmuxEnabledChanged(bool value) => Save("lrcmux", value);

    partial void OnIsLrclibEnabledChanged(bool value) => Save("lrclib", value);

    partial void OnIsEmbedEnabledChanged(bool value) => Save("embed", value);

    partial void OnFontFamilyChanged(string value) => Save("fontFamily", JsonValue.Create(value));

    partial void OnFontSizeChanged(double value) => Save("fontSize", JsonValue.Create(value));

    partial void OnFontWeightChanged(string value) => Save("fontWeight", JsonValue.Create(value));

    partial void OnLineSpacingChanged(double value) => Save("lineSpacing", JsonValue.Create(value));

    partial void OnIsWordSyncEnabledChanged(bool value) => Save("wordSync", value);

    partial void OnIsFadeInactiveEnabledChanged(bool value) => Save("fadeInactiveLines", value);

    partial void OnIsShowCreditsEnabledChanged(bool value) => Save("showCredits", value);

    partial void OnTextAlignmentChanged(string value) => Save("textAlignment", JsonValue.Create(value));

    partial void OnSyncOffsetMsChanged(double value) => Save("syncOffsetMs", JsonValue.Create((int)value));

    private void Save(string name, bool value) => Save(name, JsonValue.Create(value));

    private void Save(string name, JsonNode? value)
    {
        if (isLoading) return;
        var values = new JsonObject { [name] = value };
        _ = ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Set, JsonSerializer.SerializeToElement(values, AppJsonContext.Default.JsonObject));
    }

    private static bool ReadBool(JsonElement values, string name, bool fallback = false)
    {
        if (!values.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind == JsonValueKind.True || (value.ValueKind != JsonValueKind.False && fallback);
    }

    private static string ReadString(JsonElement values, string name, string fallback) =>
        values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;

    private static double ReadNumber(JsonElement values, string name, double fallback) =>
        values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : fallback;
}
