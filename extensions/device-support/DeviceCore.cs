using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

internal enum AppleDeviceMediaCategory
{
    Music,
    Movie,
    TvShow,
}

internal sealed record IpodMedia(string Title, string Subtitle, long DurationMs, string Path, AppleDeviceMediaCategory Category);

internal sealed record IpodPhoto(string Name, string Path);

/// <summary>What is on an iPod. Its name is that of its drive when it gives itself none, and can be empty.</summary>
internal sealed record IpodLibrary(
    string Name,
    IReadOnlyList<IpodMedia> Media,
    IReadOnlyList<IpodPhoto> Photos,
    long AudioBytes,
    long VideoBytes,
    long PhotoBytes);

/// <param name="Id">What the device knows the file by.</param>
/// <param name="Name">With its extension.</param>
/// <param name="Subtitle">The folder it is in.</param>
internal sealed record PortableItem(string Id, string Name, string Title, string Subtitle, AppleDeviceMediaCategory Category);

internal sealed record PortablePhoto(string Id, string Name);

internal sealed record PortableMedia(IReadOnlyList<PortableItem> Media, IReadOnlyList<PortablePhoto> Photos);

internal sealed record AppleIosDiskUsage(
    long TotalBytes,
    long FreeBytes,
    long AudioBytes,
    long VideoBytes,
    long PhotoBytes,
    long AppBytes,
    long DocumentsBytes,
    long BookBytes,
    long OtherBytes);

internal sealed record AppleIosBatteryInfo(int LevelPercent, bool IsCharging, bool ExternalConnected);

internal sealed record AppleIosApp(string Name, string BundleId, string Version, bool SharesFiles);

/// <summary>What an iPhone, iPad or iPod touch says about itself.</summary>
/// <param name="Build">The build of its software.</param>
/// <param name="Wallpaper">A picture file.</param>
internal sealed record AppleIosReading(
    AppleIosDiskUsage? Storage,
    AppleIosBatteryInfo? Battery,
    IReadOnlyList<AppleIosApp> Apps,
    string Build,
    string? Wallpaper);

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
/// Connected devices, which the player's shared core talks to: telling them apart (<c>native/rise-core/src/devices</c>)
/// and asking them and Windows about themselves (<c>native/rise-system/src/devices</c>).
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

    /// <summary>Leaves out a device that was ejected, until it is plugged in again.</summary>
    internal Task EjectWatchedAsync(uint number, string id) => CallAsync("devices.watch.eject", new() { ["number"] = number, ["id"] = id });

    /// <summary>Lists a device by the name it was just given.</summary>
    internal Task RenameWatchedAsync(uint number, string id, string name) => CallAsync("devices.watch.rename", new() { ["number"] = number, ["id"] = id, ["name"] = name });

    internal Task StopWatchAsync(uint number) => CallAsync("devices.watch.stop", new() { ["number"] = number });

    /// <summary>The songs, videos and photos on a device that is no drive, as far as they are found in a short time.</summary>
    internal async Task<PortableMedia> FindMediaAsync(string id, string udid) =>
        Take<PortableMedia>(await CallAsync("devices.files.media", new() { ["place"] = PlaceOf(id, udid) }).ConfigureAwait(false)) ?? new([], []);

    /// <summary>A picture of a photo: a small one when the device has it. Null when it cannot be read.</summary>
    internal async Task<byte[]?> ReadPictureAsync(AppleDeviceFile file) =>
        Take<byte[]>(await CallAsync("devices.files.picture", new() { ["place"] = PlaceOf(file.DeviceId, file.Udid), ["id"] = file.Id }).ConfigureAwait(false));

    /// <summary>Copies a file into a folder of the PC, and gives where it is then.</summary>
    internal async Task<string> CopyFileAsync(AppleDeviceFile file, string folder) =>
        Take<string>(await CallAsync("devices.files.copy", new() { ["place"] = PlaceOf(file.DeviceId, file.Udid), ["id"] = file.Id, ["name"] = file.Name, ["folder"] = folder }).ConfigureAwait(false))
        ?? throw new InvalidOperationException("The file was not copied.");

    private static JsonObject PlaceOf(string id, string udid) => new() { ["id"] = id, ["udid"] = udid, ["libraries"] = Libraries };

    /// <summary>Makes a device safe to unplug. False when something still uses it.</summary>
    internal async Task<bool> EjectAsync(string id, string? path) =>
        Take<bool>(await CallAsync("devices.eject", new() { ["id"] = id, ["path"] = path }).ConfigureAwait(false));

    /// <summary>Reads an iPhone, iPad or iPod touch. All is empty when it does not answer.</summary>
    internal async Task<AppleIosReading> ReadIosAsync(string? udid, string wallpapers) =>
        Take<AppleIosReading>(await CallAsync("devices.apple.read", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["wallpapers"] = wallpapers }).ConfigureAwait(false))
        ?? new(null, null, [], string.Empty, null);

    internal async Task<bool> RenameIosAsync(string? udid, string name) =>
        Take<bool>(await CallAsync("devices.apple.rename", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["name"] = name }).ConfigureAwait(false));

    /// <summary>Keeps the icons of apps in a folder. Gives those there are, by bundle identifier.</summary>
    internal async Task<IReadOnlyDictionary<string, string>> ReadAppIconsAsync(string? udid, IEnumerable<string> apps, string folder) =>
        Take<Dictionary<string, string>>(await CallAsync("devices.apple.icons", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["apps"] = DeviceJson.List(apps), ["folder"] = folder }).ConfigureAwait(false)) ?? [];

    /// <summary>Opens the documents an app shares. Null when it does not share any, or the device refuses.</summary>
    internal async Task<AppleAppDocuments?> OpenDocumentsAsync(string? udid, string app) =>
        Take<uint?>(await CallAsync("devices.documents.open", new() { ["libraries"] = Libraries, ["udid"] = udid ?? string.Empty, ["app"] = app }).ConfigureAwait(false)) is { } number
            ? new AppleAppDocuments(this, number)
            : null;

    internal async Task<IpodLibrary> ReadIpodAsync(string path) =>
        Take<IpodLibrary>(await CallAsync("devices.library", new() { ["path"] = path }).ConfigureAwait(false)) ?? new(string.Empty, [], [], 0, 0, 0);

    /// <summary>Gives an iPod another name, in its own files and on its drive. False when neither took it.</summary>
    internal async Task<bool> RenameIpodAsync(string path, string name) =>
        Take<bool>(await CallAsync("devices.rename", new() { ["path"] = path, ["name"] = name }).ConfigureAwait(false));

    /// <summary>Which of these wallpapers suits a device with this version of iOS.</summary>
    internal async Task<string?> PickWallpaperAsync(IReadOnlyList<string> names, string version, bool isPad) =>
        Take<string>(await CallAsync("devices.wallpaper", new() { ["names"] = DeviceJson.List(names), ["version"] = version, ["isPad"] = isPad }).ConfigureAwait(false));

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
            var now = Take<AppleFirmwareProgress>(await CallAsync("devices.firmware.progress", new() { ["number"] = number }).ConfigureAwait(false))!;
            switch (now.Step)
            {
                case AppleFirmwareStep.Done: return;
                case AppleFirmwareStep.Stopped: throw new OperationCanceledException(cancellationToken);
                case AppleFirmwareStep.Failed: throw new InvalidOperationException(now.Status);
            }
            if (now != last) progress.Report(last = now);
            await Task.Delay(150, CancellationToken.None).ConfigureAwait(false);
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
    public async Task<IReadOnlyList<AppleAppFileEntry>> ListAsync(string folder)
    {
        var entries = DeviceCore.Take<AppleAppFileEntry[]>(await core.CallAsync("devices.documents.list", new() { ["number"] = number, ["folder"] = folder }).ConfigureAwait(false)) ?? [];
        return [.. entries.OrderBy(entry => !entry.IsFolder).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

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
