using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Windows.Devices.Portable;
using Windows.Storage;

namespace Rise.DeviceSupport;

internal sealed record AppleDeviceMediaItem(
    string Title,
    string Subtitle,
    string DurationText,
    string? FilePath,
    StorageFile? StorageFile,
    AppleDeviceMediaCategory Category);

internal sealed record AppleDevicePhotoItem(
    string Name,
    string? FilePath,
    StorageFile? StorageFile);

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
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".aac", ".alac", ".wav", ".aiff", ".aif", ".flac", ".ogg",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".mkv",
    };

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".bmp", ".gif", ".tif", ".tiff",
    };

    private static readonly TimeSpan PortableScanLimit = TimeSpan.FromMilliseconds(1500);

    public static async Task<AppleDeviceLibrarySnapshot> LoadAsync(
        DeviceCore core,
        string deviceId,
        string? name,
        string? model,
        string? rootPath,
        string wallpaperFolder,
        AppleDeviceHardwareInfo? cachedHardware = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
        {
            // Reading a drive cannot be interrupted, so one that stops answering is left behind rather than waited for.
            return await LoadFromMassStorageAsync(core, deviceId, name, model, rootPath, cachedHardware).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await LoadFromPortableStorageAsync(core, deviceId, name, model, wallpaperFolder, cachedHardware, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<AppleDeviceLibrarySnapshot> LoadFromMassStorageAsync(
        DeviceCore core,
        string deviceId,
        string? name,
        string? model,
        string rootPath,
        AppleDeviceHardwareInfo? cachedHardware)
    {
        var library = await core.ReadIpodAsync(rootPath).ConfigureAwait(false);
        var hardware = cachedHardware ?? await DescribeAsync(core, deviceId, name, model, rootPath).ConfigureAwait(false);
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
        string? model,
        string wallpaperFolder,
        AppleDeviceHardwareInfo? cachedHardware,
        CancellationToken cancellationToken)
    {
        var hardware = cachedHardware ?? await DescribeAsync(core, deviceId, name, model, null).ConfigureAwait(false);
        var deviceName = string.IsNullOrWhiteSpace(name) ? hardware.DeviceType : name;
        var music = new List<AppleDeviceMediaItem>();
        var movies = new List<AppleDeviceMediaItem>();
        var tvShows = new List<AppleDeviceMediaItem>();
        var photos = new List<AppleDevicePhotoItem>();

        // The time limit starts and ends with the scan, so one that is late to start is not mistaken for a cancelled load.
        var portableTask = Task.Run(async () =>
        {
            using var portableCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            portableCts.CancelAfter(PortableScanLimit);
            try
            {
                var root = StorageDevice.FromId(deviceId);
                await ScanPortableFolderAsync(root, 0, music, movies, tvShows, photos, portableCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // Kept broad: portable device drivers fail with any HRESULT, and the time limit ends here too.
                // What was found so far is shown.
                Debug.WriteLine($"Portable storage scan ended early: {ex.Message}");
            }
        }, cancellationToken);

        var readingTask = core.ReadIosAsync(hardware.Udid, wallpaperFolder);

        // Neither can be interrupted, so a device that stops answering is left behind rather than waited for.
        await Task.WhenAll(portableTask, readingTask).WaitAsync(cancellationToken).ConfigureAwait(false);
        var reading = await readingTask.ConfigureAwait(false);

        var disk = reading.Storage;
        return new AppleDeviceLibrarySnapshot(
            deviceName,
            hardware,
            music,
            movies,
            tvShows,
            photos,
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

    private static async Task<AppleDeviceHardwareInfo> DescribeAsync(DeviceCore core, string deviceId, string? name, string? model, string? rootPath) =>
        (await core.DescribeAsync(new AppleDeviceFound(deviceId, rootPath, name ?? string.Empty, model ?? string.Empty)).ConfigureAwait(false)).Hardware;

    private static async Task ScanPortableFolderAsync(
        StorageFolder folder,
        int depth,
        List<AppleDeviceMediaItem> music,
        List<AppleDeviceMediaItem> movies,
        List<AppleDeviceMediaItem> tvShows,
        List<AppleDevicePhotoItem> photos,
        CancellationToken cancellationToken)
    {
        const int maxPhotos = 60;
        if (depth > 2 || photos.Count >= maxPhotos || cancellationToken.IsCancellationRequested) return;

        IReadOnlyList<StorageFile> files;
        try { files = await folder.GetFilesAsync().AsTask(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Kept broad, as portable device drivers fail with any HRESULT. Subfolders may still be readable.
            Debug.WriteLine($"Files of {folder.Name} could not be listed: {ex.Message}");
            files = Array.Empty<StorageFile>();
        }

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file.Name);
            if (AudioExtensions.Contains(ext))
            {
                music.Add(new AppleDeviceMediaItem(Path.GetFileNameWithoutExtension(file.Name), folder.Name, string.Empty,
                    string.IsNullOrWhiteSpace(file.Path) ? null : file.Path, file, AppleDeviceMediaCategory.Music));
            }
            else if (VideoExtensions.Contains(ext))
            {
                var category = folder.Name.Contains("TV", StringComparison.OrdinalIgnoreCase) ? AppleDeviceMediaCategory.TvShow : AppleDeviceMediaCategory.Movie;
                AddToCategory(new AppleDeviceMediaItem(Path.GetFileNameWithoutExtension(file.Name), folder.Name, string.Empty,
                    string.IsNullOrWhiteSpace(file.Path) ? null : file.Path, file, category), music, movies, tvShows);
            }
            else if (PhotoExtensions.Contains(ext) && photos.Count < maxPhotos)
            {
                photos.Add(new AppleDevicePhotoItem(file.Name, string.IsNullOrWhiteSpace(file.Path) ? null : file.Path, file));
            }
        }

        if (depth >= 2 || photos.Count >= maxPhotos) return;

        IReadOnlyList<StorageFolder> subFolders;
        try { subFolders = await folder.GetFoldersAsync().AsTask(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"Folders of {folder.Name} could not be listed: {ex.Message}");
            return;
        }

        foreach (var sub in subFolders)
        {
            if (photos.Count >= maxPhotos || cancellationToken.IsCancellationRequested) break;
            await ScanPortableFolderAsync(sub, depth + 1, music, movies, tvShows, photos, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void AddToCategory(AppleDeviceMediaItem item, List<AppleDeviceMediaItem> music, List<AppleDeviceMediaItem> movies, List<AppleDeviceMediaItem> tvShows)
    {
        switch (item.Category)
        {
            case AppleDeviceMediaCategory.Movie: movies.Add(item); break;
            case AppleDeviceMediaCategory.TvShow: tvShows.Add(item); break;
            default: music.Add(item); break;
        }
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds < 1 ? string.Empty
        : duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss")
        : duration.ToString(@"m\:ss");
}
