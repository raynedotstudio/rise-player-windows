using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace Rise.DeviceSupport;

/// <summary>A file on a device that is no drive.</summary>
/// <param name="Id">What the device knows it by.</param>
internal sealed record AppleDeviceFile(string DeviceId, string Udid, string Id, string Name);

// An item has either a path or a device file.
internal sealed record AppleDeviceMediaItem(
    string Title,
    string Subtitle,
    string DurationText,
    string? FilePath,
    AppleDeviceFile? DeviceFile,
    AppleDeviceMediaCategory Category);

internal sealed record AppleDevicePhotoItem(
    string Name,
    string? FilePath,
    AppleDeviceFile? DeviceFile);

// An installed app. Its icon is fetched after the list is shown, so the row is told when it arrives.
internal sealed partial class AppleDeviceAppItem(string name, string bundleId, string version, bool sharesFiles) : ObservableObject
{
    public string Name { get; } = name;
    public string BundleId { get; } = bundleId;
    public string Version { get; } = version;
    // Whether the app shares its Documents folder with computers (iTunes File Sharing).
    public bool SharesFiles { get; } = sharesFiles;
    public Visibility FilesChevronVisibility => SharesFiles ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    public partial string? IconPath { get; set; }
}

internal sealed record AppleDeviceLibrarySnapshot(
    string DeviceName,
    AppleDeviceHardwareInfo Hardware,
    IReadOnlyList<AppleDeviceMediaItem> Music,
    IReadOnlyList<AppleDeviceMediaItem> Movies,
    IReadOnlyList<AppleDeviceMediaItem> TvShows,
    IReadOnlyList<AppleDevicePhotoItem> Photos,
    long AudioBytes = 0,
    long VideoBytes = 0,
    long PhotoBytes = 0,
    long AppBytes = 0,
    long DocumentsBytes = 0,
    long BookBytes = 0,
    long OtherBytes = 0,
    long? TotalBytesOverride = null,
    long? FreeBytesOverride = null,
    AppleIosBatteryInfo? Battery = null,
    IReadOnlyList<AppleDeviceAppItem>? Apps = null,
    string? DeviceWallpaper = null,
    string BuildVersion = "");

internal static class AppleDeviceLibraryService
{
    public static async Task<AppleDeviceLibrarySnapshot> LoadAsync(
        DeviceCore core,
        string deviceId,
        string? name,
        string? rootPath,
        string wallpaperFolder,
        AppleDeviceHardwareInfo hardware,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
        {
            // Reading a drive cannot be interrupted, so one that stops answering is left behind rather than waited for.
            return await LoadFromMassStorageAsync(core, name, rootPath, hardware).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await LoadFromPortableStorageAsync(core, deviceId, name, wallpaperFolder, hardware, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<AppleDeviceLibrarySnapshot> LoadFromMassStorageAsync(
        DeviceCore core,
        string? name,
        string rootPath,
        AppleDeviceHardwareInfo hardware)
    {
        var library = await core.ReadIpodAsync(rootPath).ConfigureAwait(false);
        var deviceName = new[] { library.Name, name, hardware.DeviceType }
            .First(known => !string.IsNullOrWhiteSpace(known))!;
        var media = library.Media
            .Select(item => new AppleDeviceMediaItem(item.Title, item.Subtitle, FormatDuration(TimeSpan.FromMilliseconds(item.DurationMs)), item.Path, null, item.Category))
            .ToLookup(item => item.Category);
        return new AppleDeviceLibrarySnapshot(
            deviceName,
            hardware,
            media[AppleDeviceMediaCategory.Music].ToList(),
            media[AppleDeviceMediaCategory.Movie].ToList(),
            media[AppleDeviceMediaCategory.TvShow].ToList(),
            library.Photos.Select(photo => new AppleDevicePhotoItem(photo.Name, photo.Path, null)).ToList(),
            library.AudioBytes,
            library.VideoBytes,
            library.PhotoBytes);
    }

    private static async Task<AppleDeviceLibrarySnapshot> LoadFromPortableStorageAsync(
        DeviceCore core,
        string deviceId,
        string? name,
        string wallpaperFolder,
        AppleDeviceHardwareInfo hardware,
        CancellationToken cancellationToken)
    {
        var deviceName = string.IsNullOrWhiteSpace(name) ? hardware.DeviceType : name;
        var findingTask = core.FindMediaAsync(deviceId, hardware.Udid);
        var readingTask = core.ReadIosAsync(hardware.Udid, wallpaperFolder);

        // Neither can be interrupted, so a device that stops answering is left behind rather than waited for.
        await Task.WhenAll(findingTask, readingTask).WaitAsync(cancellationToken).ConfigureAwait(false);
        var found = await findingTask.ConfigureAwait(false);
        var reading = await readingTask.ConfigureAwait(false);

        AppleDeviceFile FileOf(string id, string fileName) => new(deviceId, hardware.Udid, id, fileName);
        var media = found.Media
            .Select(item => new AppleDeviceMediaItem(item.Title, item.Subtitle, string.Empty, null, FileOf(item.Id, item.Name), item.Category))
            .ToLookup(item => item.Category);
        var disk = reading.Storage;
        return new AppleDeviceLibrarySnapshot(
            deviceName,
            hardware,
            media[AppleDeviceMediaCategory.Music].ToList(),
            media[AppleDeviceMediaCategory.Movie].ToList(),
            media[AppleDeviceMediaCategory.TvShow].ToList(),
            found.Photos.Select(photo => new AppleDevicePhotoItem(photo.Name, null, FileOf(photo.Id, photo.Name))).ToList(),
            AudioBytes: disk?.AudioBytes ?? 0,
            VideoBytes: disk?.VideoBytes ?? 0,
            PhotoBytes: disk?.PhotoBytes ?? 0,
            AppBytes: disk?.AppBytes ?? 0,
            DocumentsBytes: disk?.DocumentsBytes ?? 0,
            BookBytes: disk?.BookBytes ?? 0,
            OtherBytes: disk?.OtherBytes ?? 0,
            TotalBytesOverride: disk?.TotalBytes,
            FreeBytesOverride: disk?.FreeBytes,
            Battery: reading.Battery,
            Apps: reading.Apps
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(app => new AppleDeviceAppItem(app.Name, app.BundleId, app.Version, app.SharesFiles))
                .ToList(),
            DeviceWallpaper: reading.Wallpaper,
            BuildVersion: reading.Build);
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds < 1 ? string.Empty
        : duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss")
        : duration.ToString(@"m\:ss");
}
