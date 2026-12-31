using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Rise.Player.Extensions;

namespace Rise.DeviceSupport;

public sealed record AppleDeviceHardwareInfo(
    string DeviceType,
    string Generation,
    string Color,
    string SoftwareVersion,
    string ModelNumber,
    string SerialNumber,
    string BoardName,
    string Udid = "",
    string IconPath = "");

/// <summary>A song, video or photo on a device. It has a path, or an id the device knows it by.</summary>
/// <param name="Name">Its file's name with the extension, for one that has an id.</param>
internal sealed record AppleDeviceItem(string Title, string Subtitle, long DurationMs, string? Path, string? Id, string Name);

internal enum AppleDevicePartKind { Audio, Video, Photos, Apps, Books, Documents, Other, Free }

/// <summary>A part of the storage bar.</summary>
internal sealed record AppleDevicePart(AppleDevicePartKind Kind, long Bytes, double Percent);

internal sealed record AppleDeviceSpace(long Total, long Free);

/// <summary>What the page of a device shows.</summary>
/// <param name="Build">The build of its software.</param>
/// <param name="Wallpaper">A picture file: the device's own, or one that suits its software. Null for an iPod with buttons.</param>
/// <param name="Apps">Those that share files are first.</param>
/// <param name="Space">Set when the device says it more exactly than Windows.</param>
internal sealed record AppleDeviceDetails(
    string Name,
    string Build,
    string? Wallpaper,
    IReadOnlyList<AppleDeviceItem> Music,
    IReadOnlyList<AppleDeviceItem> Movies,
    IReadOnlyList<AppleDeviceItem> TvShows,
    IReadOnlyList<AppleDeviceItem> Photos,
    IReadOnlyList<AppleIosApp> Apps,
    AppleIosBatteryInfo? Battery,
    AppleDeviceSpace? Space,
    IReadOnlyList<AppleDevicePart> Storage);

internal sealed record AppleIosBatteryInfo(int LevelPercent, bool IsCharging, bool ExternalConnected);

internal sealed record AppleIosApp(string Name, string BundleId, string Version, bool SharesFiles);

/// <summary>A file or folder that an app shares.</summary>
/// <param name="Modified">In milliseconds since 1970.</param>
internal sealed record AppleAppFileEntry(string Name, string Path, bool IsFolder, long Size, long? Modified);

internal sealed record AppleFirmwareUpdateInfo(string LatestVersion, string BuildId, string DownloadUrl, long FileSizeBytes, bool IsUpdateAvailable);

/// <summary>Software to download before it is put on a device.</summary>
/// <param name="Folder">Where it is kept.</param>
internal sealed record AppleFirmwareDownload(string Url, string Folder, string ProductType, string Version, string Build);

internal enum AppleFirmwareStep
{
    Downloading,
    /// <summary>The device must not be unplugged from here on.</summary>
    Restoring,
    Done,
    Stopped,
    Failed,
}

/// <param name="Percent">Null while that is not known.</param>
/// <param name="Status">What is being done, or why it failed.</param>
internal sealed record AppleFirmwareProgress(AppleFirmwareStep Step, double? Percent, string Status);

/// <summary>
/// Connected devices, which the player's shared core talks to: telling them apart (<c>rise-player-core/rise-core/src/devices</c>)
/// and asking them and Windows about themselves (<c>rise-player-core/rise-system/src/devices</c>).
/// </summary>
internal sealed class DeviceCore(IExtensionHost host)
{
    // Where the libimobiledevice DLLs are.
    private static readonly string Libraries = Path.GetDirectoryName(typeof(DeviceCore).Assembly.Location) ?? string.Empty;

    /// <summary>Starts to look for media devices. Gives the number the watch is known by.</summary>
    /// <param name="icons">Where the system's pictures of devices are kept.</param>
    internal async Task<uint> StartWatchAsync(string icons) =>
        Take<uint>(await CallAsync("devices.watch.start", new() { ["places"] = new JsonObject { ["libraries"] = Libraries, ["icons"] = icons } }).ConfigureAwait(false));

    /// <summary>The devices once they differ from those of a version, or after a while. Null when the watch was stopped.</summary>
    internal async Task<MediaDevicesNow?> WaitForDevicesAsync(uint number, ulong version) =>
        Take<MediaDevicesNow>(await CallAsync("devices.watch.after", new() { ["number"] = number, ["version"] = version }).ConfigureAwait(false));

    /// <summary>Makes a device safe to unplug, and leaves it out until it is plugged in again. False when something still uses it.</summary>
    internal async Task<bool> EjectAsync(uint number, string id) =>
        Take<bool>(await CallAsync("devices.watch.eject", new() { ["number"] = number, ["id"] = id }).ConfigureAwait(false));

    /// <summary>Gives a device another name. False when it did not take it.</summary>
    internal async Task<bool> RenameAsync(uint number, string id, string name) =>
        Take<bool>(await CallAsync("devices.watch.rename", new() { ["number"] = number, ["id"] = id, ["name"] = name }).ConfigureAwait(false));

    /// <summary>
    /// What the page of an Apple device shows. It is asked the first time, for half a minute at most, and then known until
    /// it is unplugged. Null when it is gone.
    /// </summary>
    /// <param name="wallpapers">Where the wallpapers of devices are kept.</param>
    internal async Task<AppleDeviceDetails?> ReadDetailsAsync(uint number, string id, string wallpapers) =>
        Take<AppleDeviceDetails>(await CallAsync("devices.watch.details", new() { ["number"] = number, ["id"] = id, ["wallpapers"] = wallpapers }).ConfigureAwait(false));

    internal Task StopWatchAsync(uint number) => CallAsync("devices.watch.stop", new() { ["number"] = number });

    /// <summary>A picture of a photo: a small one when the device has it. Null when it cannot be read.</summary>
    internal async Task<byte[]?> ReadPictureAsync(AppleDeviceFile file) =>
        Take<byte[]>(await CallAsync("devices.files.picture", new() { ["place"] = PlaceOf(file), ["id"] = file.Id }).ConfigureAwait(false));

    /// <summary>Opens a file in its default app.</summary>
    internal Task OpenFileAsync(string path) => CallAsync("devices.files.open", new() { ["path"] = path });

    /// <summary>Opens a copy of a file that is only on a device.</summary>
    internal Task OpenFileAsync(AppleDeviceFile file) =>
        CallAsync("devices.files.open", new() { ["place"] = PlaceOf(file), ["id"] = file.Id, ["name"] = file.Name });

    /// <summary>Shows a device in Explorer, by its drive or else its id.</summary>
    internal Task ShowAsync(string id, string? path) => CallAsync("devices.show", new() { ["id"] = id, ["path"] = path });

    private static JsonObject PlaceOf(AppleDeviceFile file) => new() { ["id"] = file.DeviceId, ["udid"] = file.Udid, ["libraries"] = Libraries };

    /// <summary>Keeps the icons of apps in a folder. Gives those there are, by bundle identifier.</summary>
    internal async Task<IReadOnlyDictionary<string, string>> ReadAppIconsAsync(string? udid, IEnumerable<string> apps, string folder) =>
        Take<Dictionary<string, string>>(await CallAsync("devices.apple.icons", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["apps"] = DeviceJson.List(apps), ["folder"] = folder }).ConfigureAwait(false)) ?? [];

    /// <summary>Opens the documents an app shares. Null when it does not share any, or the device refuses.</summary>
    internal async Task<AppleAppDocuments?> OpenDocumentsAsync(string? udid, string app) =>
        Take<uint?>(await CallAsync("devices.documents.open", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["app"] = app }).ConfigureAwait(false)) is { } number
            ? new AppleAppDocuments(this, number)
            : null;

    /// <summary>The newest software Apple signs for a device. Null when nobody knows, or nobody could be asked.</summary>
    internal async Task<AppleFirmwareUpdateInfo?> FindFirmwareAsync(string productType, string current) =>
        Take<AppleFirmwareUpdateInfo>(await RequestAsync("core.ask", "devices.firmware", new() { ["productType"] = productType, ["current"] = current }).ConfigureAwait(false));

    /// <summary>
    /// Updates a device, or erases it as well, and waits until that is over. Without a file or a download it gets the newest software.
    /// </summary>
    /// <exception cref="OperationCanceledException">It was stopped, and has let go of the device.</exception>
    /// <exception cref="InvalidOperationException">It failed. The message can be shown.</exception>
    internal async Task RunFirmwareAsync(string? udid, bool isErased, string? file, AppleFirmwareDownload? update,
        IProgress<AppleFirmwareProgress> progress, CancellationToken cancellationToken)
    {
        var order = new JsonObject
        {
            ["libraries"] = Libraries,
            ["udid"] = udid ?? string.Empty,
            ["isErased"] = isErased,
            ["file"] = file,
            ["update"] = update is null ? null : JsonSerializer.SerializeToNode(update, DeviceJson.Default.AppleFirmwareDownload),
        };
        var number = Take<uint>(await CallAsync("devices.firmware.start", new() { ["order"] = order }).ConfigureAwait(false));
        await using var stop = cancellationToken.Register(() => _ = CallAsync("devices.firmware.stop", new() { ["number"] = number })).ConfigureAwait(false);
        AppleFirmwareProgress? last = null;
        while (true)
        {
            // It waits for something else than the last.
            var known = last is null ? null : JsonSerializer.SerializeToNode(last, DeviceJson.Default.AppleFirmwareProgress);
            last = Take<AppleFirmwareProgress>(await CallAsync("devices.firmware.progress", new() { ["number"] = number, ["known"] = known }).ConfigureAwait(false))!;
            switch (last.Step)
            {
                case AppleFirmwareStep.Done: return;
                case AppleFirmwareStep.Stopped: throw new OperationCanceledException(cancellationToken);
                case AppleFirmwareStep.Failed: throw new InvalidOperationException(last.Status);
            }
            progress.Report(last);
        }
    }

    internal Task<JsonElement?> CallAsync(string method, JsonObject args) => RequestAsync("core.call", method, args);

    private Task<JsonElement?> RequestAsync(string service, string method, JsonObject args) =>
        host.Request(service, DeviceJson.Element(new JsonObject { ["method"] = method, ["args"] = args }));

    internal static T? Take<T>(JsonElement? answer) => answer is { } value ? DeviceJson.Read<T>(value) : default;
}

/// <summary>The documents of one app on a device. One thing is done at a time, and closing ends a copy in progress.</summary>
internal sealed class AppleAppDocuments(DeviceCore core, uint number)
{
    public const string RootPath = "/Documents";

    /// <summary>What is in a folder: folders first, each group by name.</summary>
    public async Task<IReadOnlyList<AppleAppFileEntry>> ListAsync(string folder) =>
        DeviceCore.Take<AppleAppFileEntry[]>(await core.CallAsync("devices.documents.list", new() { ["number"] = number, ["folder"] = folder }).ConfigureAwait(false)) ?? [];

    /// <summary>Copies files, and folders with all that is in them, to a folder on the PC.</summary>
    public Task SaveAsync(IEnumerable<string> paths, string folder) =>
        core.CallAsync("devices.documents.save", new() { ["number"] = number, ["paths"] = DeviceJson.List(paths), ["folder"] = folder });

    /// <summary>Copies files from the PC, over those of the same name.</summary>
    public Task AddAsync(IEnumerable<string> files, string folder) =>
        core.CallAsync("devices.documents.add", new() { ["number"] = number, ["files"] = DeviceJson.List(files), ["folder"] = folder });

    public Task DeleteAsync(IEnumerable<string> paths) =>
        core.CallAsync("devices.documents.delete", new() { ["number"] = number, ["paths"] = DeviceJson.List(paths) });

    public Task CloseAsync() => core.CallAsync("devices.documents.close", new() { ["number"] = number });
}
