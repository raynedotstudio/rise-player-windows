using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage.Pickers;

namespace Rise.App.Player.Extensions;

// The OS and player services extensions request by name (pickers, shell actions, conversion, media description).
// Payload and result shapes are JSON, so no extension type is needed here.
internal static class PlayerHostServices
{
    private static readonly ConcurrentDictionary<string, CancellationTokenSource> ConvertCancels = new(StringComparer.OrdinalIgnoreCase);

    internal static void Register()
    {
        var services = ExtensionHost.Services;

        services["player.describeMedia"] = payload =>
        {
            var path = Str(payload, "path");
            return Task.FromResult<JsonElement?>(MediaDescription.Exists(path) ? MediaDescription.For(path) : null);
        };

        // The streams, chapters and container of a file. Reading them opens it, which can take a while on a slow drive.
        services["player.inspectMedia"] = payload =>
        {
            var path = Str(payload, "path");
            if (!MediaDescription.Exists(path)) return Task.FromResult<JsonElement?>(null);
            return Task.Run<JsonElement?>(() => RiseCall.Invoke("media.inspect",
                new RiseArguments().Add("library", MpvNative.RuntimePath).Add("path", path), "", AppJsonContext.Default.JsonElement));
        };

        // A frame of a video, for one that has no picture of its own.
        services["player.videoThumbnail"] = async payload =>
        {
            var picture = await VideoThumbnailArtwork.LoadAsync(Str(payload, "path"), PlayerSettingsStore.Instance.CacheAlbumArt);
            return picture is null ? null : Json(Convert.ToBase64String(await File.ReadAllBytesAsync(picture.LocalPath)));
        };

        services["host.pickArtwork"] = async _ =>
        {
            var artwork = await Shell().PickArtworkAsync();
            return artwork == null ? null : Json(Convert.ToBase64String(artwork));
        };

        services["host.exportArtwork"] = async payload =>
        {
            await Shell().ExportArtworkAsync(Convert.FromBase64String(Str(payload, "artwork")), Str(payload, "suggestedName"));
            return null;
        };

        services["host.pickSaveDestination"] = async payload =>
        {
            var destination = await Shell().PickSaveDestinationAsync(Str(payload, "suggestedName"), Str(payload, "extension"), Str(payload, "fileTypeLabel"));
            return destination == null ? null : Json(destination);
        };

        services["host.pickFile"] = async payload =>
        {
            var picked = await PickFirstAsync(payload);
            return picked is null ? null : Json(await File.ReadAllTextAsync(picked));
        };

        services["host.pickFilePath"] = async payload =>
        {
            System.Diagnostics.Debug.WriteLine("TRACE host.pickFilePath: entered");
            var picked = await PickFirstAsync(payload);
            System.Diagnostics.Debug.WriteLine($"TRACE host.pickFilePath: result={picked ?? "<none>"}");
            return picked is null ? null : Json(picked);
        };

        services["host.defaultAppName"] = payload =>
            Task.FromResult<JsonElement?>(Json(Shell().GetDefaultAppName(Str(payload, "extensionOrPath"))));

        services["host.openFileLocation"] = payload => Run(() => Shell().OpenFileLocation(Str(payload, "path")));
        services["host.openFile"] = payload => Run(() => Shell().OpenFile(Str(payload, "path")));
        services["host.openWindowsProperties"] = payload => Run(() => Shell().OpenWindowsProperties(Str(payload, "path")));
        services["host.openWithDialog"] = payload => Run(() => Shell().OpenWithDialog(Str(payload, "path")));

        services["host.invokeFirst"] = payload =>
            ExtensionRegistry.InvokeFirst(Str(payload, "request"), Get(payload, "payload"));

        services[PlayerEvents.WindowBackdropRequest] = _ => Task.FromResult<JsonElement?>(Json(PlayerSettingsStore.Instance.HubMaterial));

        services["host.convert"] = ConvertAsync;
        services["host.convertCancel"] = payload =>
        {
            if (ConvertCancels.TryGetValue(Str(payload, "sourcePath"), out var cts)) cts.Cancel();
            return Task.FromResult<JsonElement?>(null);
        };
    }

    private static WindowsMediaPropertyStorage Shell() => new(App.CurrentWindowHandle);

    private static async Task<string?> PickFirstAsync(JsonElement? payload)
    {
        var picked = await new WindowsFilePicker(App.CurrentWindowHandle).PickFilesAsync(ReadStrings(payload, "extensions"));
        return picked.Count == 0 ? null : picked[0];
    }

    // Runs the conversion in the player's libmpv converter. Progress is broadcast as "host.convertProgress".
    private static async Task<JsonElement?> ConvertAsync(JsonElement? payload)
    {
        var sourcePath = Str(payload, "sourcePath");
        var profile = Get(payload, "profile");
        var conversion = new RiseConversion(sourcePath, Str(payload, "destinationPath"),
            Str(profile, "containerFormat"), Str(profile, "audioCodec"),
            Bool(profile, "isVideoOutput") ? Str(profile, "videoCodec") : null,
            Bool(profile, "isLossless"), Int(payload, "qualityPercent"), Deinterlace: Bool(payload, "deinterlace"));

        using var cts = new CancellationTokenSource();
        ConvertCancels[sourcePath] = cts;
        try
        {
            IProgress<double> progress = new Progress<double>(percent => PublishProgress(sourcePath, percent));
            await MediaConverter.ConvertAsync(conversion, progress.Report, cts.Token);
            return Json(true);
        }
        catch (OperationCanceledException)
        {
            return Json(false);
        }
        finally
        {
            ConvertCancels.TryRemove(sourcePath, out _);
        }
    }

    private static void PublishProgress(string sourcePath, double percent) =>
        ExtensionRegistry.Broadcast("host.convertProgress", JsonSerializer.SerializeToElement(new ConvertProgressPayload(sourcePath, percent), AppJsonContext.Default.ConvertProgressPayload));

    private static Task<JsonElement?> Run(Action action)
    {
        action();
        return Task.FromResult<JsonElement?>(null);
    }

    private static string Str(JsonElement? payload, params string[] path) =>
        Get(payload, path) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";

    private static string[] ReadStrings(JsonElement? payload, params string[] path) =>
        Get(payload, path) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "").ToArray()
            : [];

    private static bool Bool(JsonElement? payload, params string[] path) =>
        Get(payload, path) is { ValueKind: JsonValueKind.True };

    private static int Int(JsonElement? payload, params string[] path) =>
        Get(payload, path) is { } v && v.TryGetInt32(out var i) ? i : 0;

    private static JsonElement? Get(JsonElement? payload, params string[] path)
    {
        var current = payload;
        foreach (var name in path)
        {
            if (current is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var next)) return null;
            current = next;
        }
        return current;
    }

    private static JsonElement Json(string value) => JsonSerializer.SerializeToElement(value, AppJsonContext.Default.String);

    private static JsonElement Json(bool value) => JsonSerializer.SerializeToElement(value, AppJsonContext.Default.Boolean);
}
