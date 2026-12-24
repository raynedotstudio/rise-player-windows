using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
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

/// <summary>What Windows knows of an Apple device from finding it. Any of it can be empty.</summary>
/// <param name="Root">Where its drive is, for one that shows up as a drive.</param>
internal sealed record AppleDeviceFound(
    string Id,
    string? Root,
    string Name,
    string Model,
    string ModelNumber = "",
    string Firmware = "",
    string Serial = "",
    IReadOnlyList<string>? HardwareIds = null);

/// <summary>What an Apple device is. The sizes are null when it does not say.</summary>
internal sealed record AppleDeviceDescription(string Name, AppleDeviceHardwareInfo Hardware, long? TotalBytes, long? FreeBytes);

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

/// <summary>
/// Connected devices, which the player's shared core talks to: telling them apart (<c>native/rise-core/src/devices</c>)
/// and asking them and Windows about themselves (<c>native/rise-system/src/devices</c>).
/// </summary>
internal sealed class DeviceCore(IExtensionHost host)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // Where the libimobiledevice DLLs are.
    private static readonly string Libraries = Path.GetDirectoryName(typeof(DeviceCore).Assembly.Location) ?? string.Empty;

    /// <summary>What kind of media device this is; null when it is not one, such as a plain drive.</summary>
    internal async Task<MediaDeviceKind?> ClassifyAsync(MediaDeviceProbe device) =>
        Take<MediaDeviceKind?>(await CallAsync("devices.classify", new { device }).ConfigureAwait(false));

    /// <summary>Describes an Apple device from all that knows something about it. It takes a few seconds when the device does not answer.</summary>
    internal async Task<AppleDeviceDescription> DescribeAsync(AppleDeviceFound device) =>
        Take<AppleDeviceDescription>(await CallAsync("devices.describe", new { device = device with { HardwareIds = device.HardwareIds ?? [] }, libraries = Libraries }).ConfigureAwait(false))
        ?? throw new InvalidOperationException("The player did not describe the device.");

    /// <summary>The system's picture for a kind of device, kept in a folder. Null when it has none.</summary>
    internal async Task<string?> SystemIconAsync(MediaDeviceKind kind, string folder) =>
        Take<string>(await CallAsync("devices.icon", new { kind, folder }).ConfigureAwait(false));

    /// <summary>Makes a device safe to unplug. False when something still uses it.</summary>
    internal async Task<bool> EjectAsync(string id, string? path) =>
        Take<bool>(await CallAsync("devices.eject", new { id, path }).ConfigureAwait(false));

    /// <summary>Reads an iPhone, iPad or iPod touch. All is empty when it does not answer.</summary>
    internal async Task<AppleIosReading> ReadIosAsync(string? udid, string wallpapers) =>
        Take<AppleIosReading>(await CallAsync("devices.apple.read", new { libraries = Libraries, udid = udid ?? string.Empty, wallpapers }).ConfigureAwait(false))
        ?? new(null, null, [], string.Empty, null);

    internal async Task<bool> RenameIosAsync(string? udid, string name) =>
        Take<bool>(await CallAsync("devices.apple.rename", new { libraries = Libraries, udid = udid ?? string.Empty, name }).ConfigureAwait(false));

    /// <summary>Keeps the icons of apps in a folder. Gives those there are, by bundle identifier.</summary>
    internal async Task<IReadOnlyDictionary<string, string>> ReadAppIconsAsync(string? udid, IEnumerable<string> apps, string folder) =>
        Take<Dictionary<string, string>>(await CallAsync("devices.apple.icons", new { libraries = Libraries, udid = udid ?? string.Empty, apps = apps.ToArray(), folder }).ConfigureAwait(false)) ?? [];

    /// <summary>Opens the documents an app shares. Null when it does not share any, or the device refuses.</summary>
    internal async Task<AppleAppDocuments?> OpenDocumentsAsync(string? udid, string app) =>
        Take<uint?>(await CallAsync("devices.documents.open", new { libraries = Libraries, udid = udid ?? string.Empty, app }).ConfigureAwait(false)) is { } number
            ? new AppleAppDocuments(this, number)
            : null;

    internal async Task<IpodLibrary> ReadIpodAsync(string path) =>
        Take<IpodLibrary>(await CallAsync("devices.library", new { path }).ConfigureAwait(false)) ?? new(string.Empty, [], [], 0, 0, 0);

    /// <summary>Gives an iPod another name, in its own files and on its drive. False when neither took it.</summary>
    internal async Task<bool> RenameIpodAsync(string path, string name) =>
        Take<bool>(await CallAsync("devices.rename", new { path, name }).ConfigureAwait(false));

    /// <summary>Which of these wallpapers suits a device with this version of iOS.</summary>
    internal async Task<string?> PickWallpaperAsync(IReadOnlyList<string> names, string version, bool isPad) =>
        Take<string>(await CallAsync("devices.wallpaper", new { names, version, isPad }).ConfigureAwait(false));

    /// <summary>The newest software Apple signs for a device. Null when nobody knows, or nobody could be asked.</summary>
    internal async Task<AppleFirmwareUpdateInfo?> FindFirmwareAsync(string productType, string current) =>
        Take<AppleFirmwareUpdateInfo>(await RequestAsync("core.ask", "devices.firmware", new { productType, current }).ConfigureAwait(false));

    internal Task<JsonElement?> CallAsync(string method, object args) => RequestAsync("core.call", method, args);

    private Task<JsonElement?> RequestAsync(string service, string method, object args) =>
        host.Request(service, JsonSerializer.SerializeToElement(new { method, args }, Wire));

    internal static T? Take<T>(JsonElement? answer) => answer is { } value ? value.Deserialize<T>(Wire) : default;
}

/// <summary>The documents of one app on a device. One thing is done at a time, and closing ends a copy in progress.</summary>
internal sealed class AppleAppDocuments(DeviceCore core, uint number)
{
    public const string RootPath = "/Documents";

    /// <summary>What is in a folder: folders first, each group by name.</summary>
    public async Task<IReadOnlyList<AppleAppFileEntry>> ListAsync(string folder)
    {
        var entries = DeviceCore.Take<AppleAppFileEntry[]>(await core.CallAsync("devices.documents.list", new { number, folder }).ConfigureAwait(false)) ?? [];
        return [.. entries.OrderBy(entry => !entry.IsFolder).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Copies files, and folders with all that is in them, to a folder on the PC.</summary>
    public Task SaveAsync(IEnumerable<string> paths, string folder) =>
        core.CallAsync("devices.documents.save", new { number, paths = paths.ToArray(), folder });

    /// <summary>Copies files from the PC, over those of the same name.</summary>
    public Task AddAsync(IEnumerable<string> files, string folder) =>
        core.CallAsync("devices.documents.add", new { number, files = files.ToArray(), folder });

    public Task DeleteAsync(IEnumerable<string> paths) =>
        core.CallAsync("devices.documents.delete", new { number, paths = paths.ToArray() });

    public Task CloseAsync() => core.CallAsync("devices.documents.close", new { number });
}
