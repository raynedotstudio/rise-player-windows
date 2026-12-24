using System;
using System.Collections.Generic;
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

/// <summary>Everything known about an Apple device. An iPod's description of itself is read from its drive.</summary>
internal sealed record AppleDeviceClues(
    string? Name = null,
    string? Model = null,
    string? RootPath = null,
    string? UsbProduct = null,
    string? Serial = null,
    string? DiskRevision = null,
    string? Firmware = null,
    string? ModelNumber = null,
    string? Udid = null,
    string? Colour = null,
    string? HardwareModel = null);

/// <summary>What an iPhone, iPad or iPod touch says it is.</summary>
internal sealed record AppleDeviceAnswer(
    string DeviceName,
    string DeviceClass,
    string ProductType,
    string ProductVersion,
    string DeviceColor,
    string DeviceEnclosureColor,
    string HardwareModel,
    string SerialNumber,
    string ModelNumber,
    string UniqueDeviceId);

internal enum AppleDeviceMediaCategory
{
    Music,
    Movie,
    TvShow,
}

internal sealed record IpodMedia(string Title, string Subtitle, long DurationMs, string Path, AppleDeviceMediaCategory Category);

internal sealed record IpodPhoto(string Name, string Path);

/// <summary>What is on an iPod. Its name is empty when it does not say.</summary>
internal sealed record IpodLibrary(
    string Name,
    IReadOnlyList<IpodMedia> Media,
    IReadOnlyList<IpodPhoto> Photos,
    long AudioBytes,
    long VideoBytes,
    long PhotoBytes);

/// <summary>What an iOS device answered, as property lists.</summary>
internal sealed record AppleIosAnswers(
    string? Metrics = null,
    string? DiskUsage = null,
    string? Battery = null,
    string? Apps = null,
    long MediaAudioBytes = 0,
    long MediaVideoBytes = 0);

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

internal sealed record AppleIosTelemetry(AppleIosDiskUsage? Storage, AppleIosBatteryInfo? Battery, IReadOnlyList<AppleIosApp> Apps);

internal sealed record AppleFirmwareUpdateInfo(string LatestVersion, string BuildId, string DownloadUrl, long FileSizeBytes, bool IsUpdateAvailable);

/// <summary>
/// The device logic the player shares with its macOS and Linux versions (<c>native/rise-core/src/devices</c>): telling
/// devices apart, reading what they say about themselves, and what is on an iPod.
/// </summary>
internal sealed class DeviceCore(IExtensionHost host)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>What kind of media device this is; null when it is not one, such as a plain drive.</summary>
    internal async Task<MediaDeviceKind?> ClassifyAsync(MediaDeviceProbe device) =>
        Take<MediaDeviceKind?>(await CallAsync("devices.classify", new { device }).ConfigureAwait(false));

    internal async Task<AppleDeviceHardwareInfo> IdentifyAsync(AppleDeviceClues clues) =>
        Take<AppleDeviceHardwareInfo>(await CallAsync("devices.identify", new { clues }).ConfigureAwait(false))
        ?? throw new InvalidOperationException("The player did not identify the device.");

    /// <summary>Asks a device what it is, through Apple's service. Null without that service, or with the device locked.</summary>
    internal async Task<AppleDeviceAnswer?> AskAsync(string? udid) =>
        Take<AppleDeviceAnswer>(await CallAsync("devices.ask", new { udid = udid ?? string.Empty }).ConfigureAwait(false));

    internal async Task<AppleIosTelemetry> ReadTelemetryAsync(AppleIosAnswers answers) =>
        Take<AppleIosTelemetry>(await CallAsync("devices.telemetry", new { answers }).ConfigureAwait(false)) ?? new(null, null, []);

    /// <summary>The name an iPod gives itself.</summary>
    internal async Task<string?> ReadIpodNameAsync(string path) => Take<string>(await CallAsync("devices.name", new { path }).ConfigureAwait(false));

    internal async Task<IpodLibrary> ReadIpodAsync(string path) =>
        Take<IpodLibrary>(await CallAsync("devices.library", new { path }).ConfigureAwait(false)) ?? new(string.Empty, [], [], 0, 0, 0);

    /// <summary>False when the device is not an iPod that keeps its name in a file.</summary>
    internal async Task<bool> RenameIpodAsync(string path, string name) =>
        Take<bool>(await CallAsync("devices.rename", new { path, name }).ConfigureAwait(false));

    /// <summary>Which of these wallpapers suits a device with this version of iOS.</summary>
    internal async Task<string?> PickWallpaperAsync(IReadOnlyList<string> names, string version, bool isPad) =>
        Take<string>(await CallAsync("devices.wallpaper", new { names, version, isPad }).ConfigureAwait(false));

    /// <summary>The newest software Apple signs for a device. Null when nobody knows, or nobody could be asked.</summary>
    internal async Task<AppleFirmwareUpdateInfo?> FindFirmwareAsync(string productType, string current) =>
        Take<AppleFirmwareUpdateInfo>(await RequestAsync("core.ask", "devices.firmware", new { productType, current }).ConfigureAwait(false));

    private Task<JsonElement?> CallAsync(string method, object args) => RequestAsync("core.call", method, args);

    private Task<JsonElement?> RequestAsync(string service, string method, object args) =>
        host.Request(service, JsonSerializer.SerializeToElement(new { method, args }, Wire));

    private static T? Take<T>(JsonElement? answer) => answer is { } value ? value.Deserialize<T>(Wire) : default;
}
