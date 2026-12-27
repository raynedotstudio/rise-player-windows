using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Rise.Player.Extensions;

[assembly: RiseExtension(typeof(Rise.Amm.AmmExtension))]

namespace Rise.Amm;

// Named requests the player can make. Payloads and results are the JSON DTOs in MediaTagModels.cs.
public sealed class AmmExtension : IRiseExtension
{
    private PropertiesShell? propertiesWindow;
    private ConvertWindow? convertWindow;
    private AmmHostServices? hostServices;
    private DispatcherQueue? uiQueue;
    private CurrentMediaInfo? currentMedia;

    private CurrentMediaInfo RequireCurrentMedia() =>
        currentMedia ?? throw new InvalidOperationException(ResourceStrings.Get("Errors_No_Media_Playing"));

    // The player sends the path of the item the menu was opened for. Null when the request has no path.
    private static string? PathFrom(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } value
            ? value
            : null;

    public void Initialize(IExtensionHost host)
    {
        // Windows must be created on the UI thread. The player calls Handle from its UI thread, so capture it here.
        uiQueue = DispatcherQueue.GetForCurrentThread();
        hostServices = new AmmHostServices(host);

        host.AddMenuItem(new ExtensionMenuItem(
            ResourceStrings.Get("Menu_Properties"),
            "amm.openCurrent",
            "\uF0E3",
            new ExtensionShortcut("I", Ctrl: true)));
        host.AddMenuItem(new ExtensionMenuItem(ResourceStrings.Get("Menu_Convert"), "amm.convertCurrent", "\uE8AB"));

        host.Subscribe("player.currentMedia", payload => currentMedia = Deserialize<CurrentMediaInfo>(payload));
        host.Handle("amm.openCurrent", payload => OnUiAsync(async () => await OpenProperties(PathFrom(payload) ?? RequireCurrentMedia().Path, host)));
        host.Handle("amm.convertCurrent", payload => OnUiAsync(() =>
        {
            var media = PathFrom(payload) is { } path ? new CurrentMediaInfo(path, string.Empty, string.Empty, string.Empty, false) : RequireCurrentMedia();
            OpenConvert(media.Path, media.IsVideo);
            return Task.CompletedTask;
        }));
        host.Handle("amm.openForPath", payload => OnUiAsync(async () => await OpenProperties(Deserialize<PathRequest>(payload).Path, host)));
        host.Handle("amm.openAlbum", payload => OnUiAsync(async () => await OpenAlbumProperties(Deserialize<PathsRequest>(payload).Paths, host)));
        host.Handle("launch.file", payload => OnLaunch(payload, host));
        host.Handle("amm.saveRequest", payload => SaveFromPlayerAsync(payload));

        host.Handle("amm.read", async payload =>
        {
            var request = Deserialize<ReadRequest>(payload);
            return Serialize(await hostServices.Tags.ReadAsync(request.Input, request.DefaultAppName));
        });

        host.Handle("amm.save", async payload =>
        {
            await hostServices.Tags.SaveAsync(Deserialize<MediaTagUpdate>(payload));
            return null;
        });

        host.Handle("amm.copyMetadata", async payload =>
        {
            var request = Deserialize<CopyMetadataRequest>(payload);
            await hostServices.Tags.CopyMetadataAsync(request.SourcePath, request.DestinationPath);
            return null;
        });
    }

    private async Task OpenProperties(string path, IExtensionHost host)
    {
        var input = await DescribeAsync(path, host);
        var data = await hostServices!.Tags.ReadAsync(input);
        var lyricsAvailable = await hostServices.IsLyricsExtensionAvailableAsync();
        ShowProperties(() => new PropertiesWindow(data, hostServices, update => SaveThroughPlayerAsync(update, host), lyricsAvailable));
    }

    private async Task OpenAlbumProperties(IReadOnlyList<string> paths, IExtensionHost host)
    {
        var album = await hostServices!.Tags.ReadAlbumAsync(paths);
        ShowProperties(() => new AlbumPropertiesWindow(album, hostServices, update => SaveThroughPlayerAsync(update, host)));
    }

    private void ShowProperties(Func<PropertiesShell> create)
    {
        propertiesWindow?.Close();
        var window = create();
        propertiesWindow = window;
        // Closed can arrive after a replacement window has been stored, and must not clear that one.
        window.Closed += (_, _) => { if (ReferenceEquals(propertiesWindow, window)) propertiesWindow = null; };
        window.Activate();
    }

    private void OpenConvert(string sourcePath, bool isVideo)
    {
        if (convertWindow != null)
        {
            convertWindow.Activate();
            return;
        }
        convertWindow = new ConvertWindow(sourcePath, isVideo, hostServices!);
        convertWindow.Closed += (_, _) => convertWindow = null;
        convertWindow.Activate();
    }

    // The player owns the playback stop and reopen around a write. The extension only supplies the write.
    private static async Task<(bool Success, string? Error)> SaveThroughPlayerAsync<T>(T update, IExtensionHost host)
    {
        var response = await host.Request("player.writeWithPlaybackPaused", Serialize(update));
        if (response is not { ValueKind: JsonValueKind.Object } r) return (false, ResourceStrings.Get("Errors_Player_No_Response"));
        var success = r.TryGetProperty("success", out var s) && s.GetBoolean();
        var error = r.TryGetProperty("error", out var e) ? e.GetString() : null;
        return (success, error);
    }

    private async Task<JsonElement?> SaveFromPlayerAsync(JsonElement? payload)
    {
        // The songs of an album come together.
        if (payload is { ValueKind: JsonValueKind.Object } update && update.TryGetProperty("paths", out _))
            await hostServices!.Tags.SaveAlbumAsync(Deserialize<AlbumUpdate>(payload));
        else
            await hostServices!.Tags.SaveAsync(Deserialize<MediaTagUpdate>(payload));
        return Serialize(new { success = true });
    }

    private async Task<JsonElement?> OnLaunch(JsonElement? payload, IExtensionHost host)
    {
        var request = Deserialize<LaunchRequest>(payload);
        await OnUiAsync(async () =>
        {
            if (request.Mode == "--amm-convert") OpenConvert(request.Path, isVideo: false);
            else await OpenProperties(request.Path, host);
        });
        return Serialize(true);
    }

    // Runs the work on the UI thread and resolves when it finishes, so callers can await windows being opened.
    private async Task<JsonElement?> OnUiAsync(Func<Task> action)
    {
        var queue = uiQueue;
        if (queue == null || queue.HasThreadAccess)
        {
            await action();
            return null;
        }
        var tcs = new TaskCompletionSource();
        if (!queue.TryEnqueue(async () =>
        {
            try { await action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        }))
        {
            throw new InvalidOperationException("The UI queue is unavailable.");
        }
        await tcs.Task;
        return null;
    }

    private async Task<MediaTagInput> DescribeAsync(string path, IExtensionHost host)
    {
        var response = await host.Request("player.describeMedia", Serialize(new PathRequest(path)));
        return Deserialize<MediaTagInput>(response);
    }

    private static T Deserialize<T>(JsonElement? payload) =>
        payload is { } p
            ? p.Deserialize<T>(AmmJson.Options) ?? throw new ArgumentException($"Missing payload for {typeof(T).Name}.")
            : throw new ArgumentException($"Missing payload for {typeof(T).Name}.");

    private static JsonElement? Serialize<T>(T value) => JsonSerializer.SerializeToElement(value, AmmJson.Options);
}

public sealed record PathRequest(string Path);

public sealed record PathsRequest(IReadOnlyList<string> Paths);

public sealed record CurrentMediaInfo(string Path, string Title, string Artist, string Album, bool IsVideo);

public sealed record LaunchRequest(string Mode, string Path);

public sealed record ReadRequest(MediaTagInput Input, string? DefaultAppName);

public sealed record CopyMetadataRequest(string SourcePath, string DestinationPath);
