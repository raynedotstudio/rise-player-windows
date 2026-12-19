using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Extensions;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rise.App.Player;

// The lyrics settings the lyrics extension stores. The player reads and writes them through the extension's requests only.
public sealed partial class LyricsSettingsViewModel : ObservableObject
{
    private bool isLoading;

    [ObservableProperty]
    public partial bool IsInternetFallbackEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsInternetUntimedEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsUnisonEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsLrcmuxEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsLrclibEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsEmbedEnabled { get; set; }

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
            IsInternetUntimedEnabled = ReadBool(values, "internetUntimed");
            IsUnisonEnabled = ReadBool(values, "unison");
            IsLrcmuxEnabled = ReadBool(values, "lrcmux");
            IsLrclibEnabled = ReadBool(values, "lrclib");
            IsEmbedEnabled = ReadBool(values, "embed");
        }
        finally
        {
            isLoading = false;
        }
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

    private void Save(string name, bool value)
    {
        if (isLoading) return;
        var values = new JsonObject { [name] = value };
        _ = ExtensionRegistry.InvokeFirst(LyricsSettingsRequests.Set, JsonSerializer.SerializeToElement(values));
    }

    private static bool ReadBool(JsonElement values, string name) =>
        values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
