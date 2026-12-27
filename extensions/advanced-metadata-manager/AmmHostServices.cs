using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.Amm;

// Named host requests. A null response means the host has no handler or the operation was cancelled/failed.
public sealed class AmmHostServices
{
    private readonly IExtensionHost host;
    private readonly ConcurrentDictionary<string, Action<double>> progressSinks = new(StringComparer.OrdinalIgnoreCase);

    public AmmHostServices(IExtensionHost host)
    {
        this.host = host;
        Tags = new MediaTagService(new TagCore(host));
        host.Subscribe("host.convertProgress", OnConvertProgress);
        host.Subscribe("player.windowBackground", payload => WindowBackdropChanged?.Invoke(AsString(payload) ?? "Mica"));
    }

    /// <summary>Reads and writes the metadata of files.</summary>
    public MediaTagService Tags { get; }

    // The player's window background ("Tabbed", "Mica" or "Acrylic"). Defaults to Mica when the player does not answer.
    public async Task<string> GetWindowBackdropAsync()
    {
        var result = await host.Request("host.windowBackdrop", null);
        return AsString(result) ?? "Mica";
    }

    // Fires with the new window background whenever the player changes it.
    public event Action<string>? WindowBackdropChanged;

    public async Task<byte[]?> PickArtworkAsync()
    {
        var result = await host.Request("host.pickArtwork", null);
        return result is { ValueKind: JsonValueKind.String } element ? Convert.FromBase64String(element.GetString()!) : null;
    }

    /// <summary>What is inside a file. Null when the player cannot open it.</summary>
    public async Task<MediaInspection?> InspectAsync(string path)
    {
        try
        {
            return Deserialize<MediaInspection>(await host.Request("player.inspectMedia", Payload(new { path })));
        }
        catch (Exception ex)
        {
            // The request runs player code, so any type can arrive. The window shows what the tags say instead.
            System.Diagnostics.Debug.WriteLine($"'{path}' could not be looked into: {ex.Message}");
            return null;
        }
    }

    /// <summary>A frame of a video, as a picture. Null when Windows has none.</summary>
    public async Task<byte[]?> GetVideoStillAsync(string path)
    {
        try
        {
            return AsString(await host.Request("player.videoThumbnail", Payload(new { path }))) is { Length: > 0 } picture ? Convert.FromBase64String(picture) : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"'{path}' has no thumbnail: {ex.Message}");
            return null;
        }
    }

    public Task ExportArtworkAsync(byte[] artwork, string suggestedName) =>
        host.Request("host.exportArtwork", Payload(new { artwork = Convert.ToBase64String(artwork), suggestedName }));

    public async Task<string?> PickSaveDestinationAsync(string suggestedName, string extension, string fileTypeLabel)
    {
        var result = await host.Request("host.pickSaveDestination", Payload(new { suggestedName, extension, fileTypeLabel }));
        return AsString(result);
    }

    // Lyrics are available when any installed extension answers the lyrics plain-text request.
    public async Task<bool> IsLyricsExtensionAvailableAsync()
    {
        var result = await host.Request("host.invokeFirst", Payload(new { request = "lyrics.plainText", payload = (object?)null }));
        return result is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined };
    }

    public async Task<string?> PickLrcLyricsAsync()
    {
        var result = await host.Request("host.pickFile", Payload(new { extensions = new[] { ".lrc" } }));
        return AsString(result);
    }

    /// <summary>The path of a file of subtitles. Null when none was chosen.</summary>
    public async Task<string?> PickSubtitlesAsync() =>
        AsString(await host.Request("host.pickFilePath", Payload(new { extensions = new[] { ".srt", ".vtt", ".ass", ".ssa" } })));

    public async Task<string> GetDefaultAppNameAsync(string extensionOrPath)
    {
        var result = await host.Request("host.defaultAppName", Payload(new { extensionOrPath }));
        return AsString(result) ?? string.Empty;
    }

    public Task OpenFileLocationAsync(string path) =>
        host.Request("host.openFileLocation", Payload(new { path }));

    public Task OpenFileAsync(string path) =>
        host.Request("host.openFile", Payload(new { path }));

    public Task OpenWindowsPropertiesAsync(string path) =>
        host.Request("host.openWindowsProperties", Payload(new { path }));

    public Task OpenWithDialogAsync(string path) =>
        host.Request("host.openWithDialog", Payload(new { path }));

    // Progress arrives as "host.convertProgress" events. The subscription is made once, in Subscribe, and
    // routes to whichever convert call is active for the matching source path.
    public async Task ConvertAsync(MediaConvertRequest request, Action<double> onProgress, CancellationToken cancellationToken)
    {
        progressSinks[request.SourcePath] = onProgress;
        using var registration = cancellationToken.Register(() =>
            _ = host.Request("host.convertCancel", Payload(new { sourcePath = request.SourcePath })));

        try
        {
            var result = await host.Request("host.convert", Payload(request));
            cancellationToken.ThrowIfCancellationRequested();
            if (result is not { ValueKind: JsonValueKind.True })
                throw new InvalidOperationException(ResourceStrings.Get("Errors_Conversion_Failed_Default"));
        }
        finally
        {
            progressSinks.TryRemove(request.SourcePath, out _);
        }
    }

    private void OnConvertProgress(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p) return;
        if (!p.TryGetProperty("sourcePath", out var src) || src.GetString() is not { } path) return;
        if (!p.TryGetProperty("percent", out var percent) || !percent.TryGetDouble(out var value)) return;
        if (progressSinks.TryGetValue(path, out var sink)) sink(value);
    }

    public Task<AmmOnlineLyrics?> FetchUnisonLyricsAsync(string title, string artist, string album, double? durationSeconds) =>
        FetchOnlineLyricsAsync("unison", title, artist, album, durationSeconds);

    public Task<AmmOnlineLyrics?> FetchLrclibLyricsAsync(string title, string artist, string album, double durationSeconds) =>
        FetchOnlineLyricsAsync("lrclib", title, artist, album, durationSeconds);

    // Asks the lyrics extension for one provider's result. Returns null when the lyrics extension is not installed or has no match.
    private async Task<AmmOnlineLyrics?> FetchOnlineLyricsAsync(string provider, string title, string artist, string album, double? durationSeconds)
    {
        var result = await host.Request("host.invokeFirst", Payload(new
        {
            request = "lyrics.fetchOnline",
            payload = new { provider, title, artist, album, durationSeconds = durationSeconds ?? 0 },
        }));
        return Deserialize<AmmOnlineLyrics>(result);
    }

    private static JsonElement? Payload<T>(T value) => JsonSerializer.SerializeToElement(value, AmmJson.Options);

    private static string? AsString(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

    private static T? Deserialize<T>(JsonElement? element) where T : class =>
        element is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined }
            ? element.Value.Deserialize<T>(AmmJson.Options)
            : null;
}
