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
    byte[]? WallpaperPng = null,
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
        string deviceId,
        string? name,
        string? model,
        string? rootPath,
        AppleDeviceHardwareInfo? cachedHardware = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
        {
            return await Task.Run(() => LoadFromMassStorage(deviceId, name, model, rootPath, cachedHardware, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }

        return await LoadFromPortableStorageAsync(deviceId, name, model, cachedHardware, cancellationToken).ConfigureAwait(false);
    }

    private static AppleDeviceLibrarySnapshot LoadFromMassStorage(
        string deviceId,
        string? name,
        string? model,
        string rootPath,
        AppleDeviceHardwareInfo? cachedHardware,
        CancellationToken cancellationToken)
    {
        AppleDeviceHardwareInfo hardware;
        if (cachedHardware is not null)
        {
            hardware = cachedHardware;
        }
        else
        {
            var sysInfo = SafeReadAllText(Path.Combine(rootPath, "iPod_Control", "Device", "SysInfo"));
            var sysInfoExtended = SafeReadAllText(Path.Combine(rootPath, "iPod_Control", "Device", "SysInfoExtended"));
            var (usbPid, diskSerial, firmwareRev) = MediaDeviceService.QueryUsbStorageIdentity(deviceId, rootPath);
            hardware = AppleDeviceParser.ParseHardwareInfo(sysInfo, sysInfoExtended, name, model, usbPid, diskSerial, firmwareRev);
        }

        var deviceName = string.Empty;
        var deviceInfoPath = Path.Combine(rootPath, "iPod_Control", "iTunes", "DeviceInfo");
        if (File.Exists(deviceInfoPath))
        {
            try { deviceName = AppleDeviceParser.ParseDeviceInfoName(File.ReadAllBytes(deviceInfoPath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The database or volume label names the device instead.
                Debug.WriteLine($"iPod DeviceInfo could not be read: {ex.Message}");
            }
        }

        var music = new List<AppleDeviceMediaItem>();
        var movies = new List<AppleDeviceMediaItem>();
        var tvShows = new List<AppleDeviceMediaItem>();
        long audioBytes = 0;
        long videoBytes = 0;

        var diskSizes = BuildDirectoryFileSizeMap(Path.Combine(rootPath, "iPod_Control", "Music"), cancellationToken);
        long totalMusicDirBytes = 0;
        foreach (var kv in diskSizes)
            totalMusicDirBytes += kv.Value;

        var dbPath = Path.Combine(rootPath, "iPod_Control", "iTunes", "iTunesDB");
        if (File.Exists(dbPath))
        {
            try
            {
                var bytes = File.ReadAllBytes(dbPath);
                if (string.IsNullOrWhiteSpace(deviceName))
                    deviceName = AppleDeviceParser.ParseMasterPlaylistName(bytes);
                foreach (var entry in AppleDeviceParser.Parse(bytes))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fullPath = AppleDeviceParser.ConvertIpodPath(rootPath, entry.RelativeOrFullPath);
                    if (string.IsNullOrEmpty(fullPath)) continue;

                    long fileSize;
                    if (diskSizes.Count > 0)
                    {
                        if (!diskSizes.TryGetValue(fullPath, out fileSize))
                        {
                            if (!File.Exists(fullPath)) continue;
                            fileSize = entry.FileSizeBytes;
                        }
                    }
                    else
                    {
                        if (!File.Exists(fullPath)) continue;
                        fileSize = entry.FileSizeBytes;
                    }

                    AddToCategory(ToMediaItem(entry, fullPath), music, movies, tvShows);
                    if (entry.Category == AppleDeviceMediaCategory.Music) audioBytes += fileSize;
                    else if (entry.Category is AppleDeviceMediaCategory.Movie or AppleDeviceMediaCategory.TvShow) videoBytes += fileSize;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Kept broad: a damaged database fails inside the parser. Entries read so far are kept, and with none
                // the media folders are scanned instead.
                Debug.WriteLine($"iTunesDB could not be read: {ex.Message}");
            }
        }

        if (totalMusicDirBytes > 0)
            audioBytes = Math.Max(audioBytes, Math.Max(0L, totalMusicDirBytes - videoBytes));

        if (string.IsNullOrWhiteSpace(deviceName))
        {
            try
            {
                var drive = new DriveInfo(rootPath);
                if (drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel))
                    deviceName = drive.VolumeLabel;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Not every root path is a drive (ArgumentException). The name Windows gave the device is used.
                Debug.WriteLine($"Volume label could not be read: {ex.Message}");
            }
        }

        if (string.IsNullOrWhiteSpace(deviceName))
            deviceName = string.IsNullOrWhiteSpace(name) ? hardware.DeviceType : name;

        if (music.Count == 0 && movies.Count == 0 && tvShows.Count == 0)
            ScanMassStorageMediaFolders(rootPath, music, movies, tvShows, cancellationToken);

        var photos = ScanMassStoragePhotos(rootPath, cancellationToken);
        var photoBytes = SumFileSizes(photos);
        if (photoBytes == 0)
            photoBytes = SumDirectorySize(Path.Combine(rootPath, "iPod_Control", "Photos"), cancellationToken);

        return new AppleDeviceLibrarySnapshot(deviceName, hardware, music, movies, tvShows, photos, audioBytes, videoBytes, photoBytes, 0);
    }

    private static Dictionary<string, long> BuildDirectoryFileSizeMap(string dir, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return map;

        try
        {
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                map[fi.FullName] = fi.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Files measured before the device went are kept. The database's own sizes stand in for the rest.
            Debug.WriteLine($"iPod music folder could not be measured: {ex.Message}");
        }

        return map;
    }

    private static long SumFileSizes(IReadOnlyList<AppleDevicePhotoItem> items)
    {
        long total = 0;
        foreach (var item in items)
            total += SafeFileLength(item.FilePath);
        return total;
    }

    private static long SumDirectorySize(string dir, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var file in EnumerateFilesSafe(dir, cancellationToken))
            total += SafeFileLength(file);
        return total;
    }

    private static long SafeFileLength(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; } // Gone or unreadable, so it counts for nothing.
    }

    private static void ScanMassStorageMediaFolders(
        string rootPath,
        List<AppleDeviceMediaItem> music,
        List<AppleDeviceMediaItem> movies,
        List<AppleDeviceMediaItem> tvShows,
        CancellationToken cancellationToken)
    {
        string[] candidateDirs =
        [
            Path.Combine(rootPath, "iPod_Control", "Music"),
            Path.Combine(rootPath, "Music"),
            Path.Combine(rootPath, "Movies"),
            Path.Combine(rootPath, "Videos"),
            Path.Combine(rootPath, "TV Shows"),
        ];

        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir)) continue;
            var isTvDir = dir.EndsWith("TV Shows", StringComparison.OrdinalIgnoreCase);

            foreach (var file in EnumerateFilesSafe(dir, cancellationToken))
            {
                var ext = Path.GetExtension(file);
                if (!AudioExtensions.Contains(ext) && !VideoExtensions.Contains(ext)) continue;

                var category = VideoExtensions.Contains(ext)
                    ? (isTvDir ? AppleDeviceMediaCategory.TvShow : AppleDeviceMediaCategory.Movie)
                    : AppleDeviceMediaCategory.Music;

                AddToCategory(ReadTagLibItem(file, category), music, movies, tvShows);
            }
        }
    }

    private static List<AppleDevicePhotoItem> ScanMassStoragePhotos(string rootPath, CancellationToken cancellationToken)
    {
        var photos = new List<AppleDevicePhotoItem>();
        string[] photoDirs =
        [
            Path.Combine(rootPath, "Photos"),
            Path.Combine(rootPath, "DCIM"),
            Path.Combine(rootPath, "Pictures"),
        ];

        foreach (var dir in photoDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in EnumerateFilesSafe(dir, cancellationToken))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}Thumbs{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!PhotoExtensions.Contains(Path.GetExtension(file)))
                    continue;

                photos.Add(new AppleDevicePhotoItem(Path.GetFileName(file), file, null));
            }
        }

        return photos;
    }

    private static async Task<AppleDeviceLibrarySnapshot> LoadFromPortableStorageAsync(
        string deviceId,
        string? name,
        string? model,
        AppleDeviceHardwareInfo? cachedHardware,
        CancellationToken cancellationToken)
    {
        var hardware = cachedHardware ?? AppleDeviceParser.ParseHardwareInfo(null, null, name, model);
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

        var telemetryTask = Task.Run(() =>
        {
            try { return LibimobiledeviceBridge.QueryTelemetry(hardware.Udid); }
            catch (Exception ex)
            {
                // The media found by the scan is still worth showing without telemetry.
                Debug.WriteLine($"Device telemetry failed: {ex}");
                return (AppleIosTelemetry?)null;
            }
        }, cancellationToken);

        // Neither native call can be interrupted, so a device that stops answering is left behind rather than waited for.
        await Task.WhenAll(portableTask, telemetryTask).WaitAsync(cancellationToken).ConfigureAwait(false);
        var telemetry = await telemetryTask.ConfigureAwait(false);

        var disk = telemetry?.DiskUsage;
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
            Battery: telemetry?.Battery,
            Apps: telemetry?.Apps,
            WallpaperPng: telemetry?.WallpaperPng,
            BuildVersion: telemetry?.BuildVersion ?? string.Empty);
    }

    public static bool RenameMassStorageDevice(string rootPath, string newName)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(newName))
            return false;

        var trimmed = newName.Trim();
        var updatedAny = false;
        try
        {
            var iTunesDir = Path.Combine(rootPath, "iPod_Control", "iTunes");
            if (Directory.Exists(iTunesDir))
            {
                var deviceInfoPath = Path.Combine(iTunesDir, "DeviceInfo");
                var existingLen = File.Exists(deviceInfoPath) ? Math.Max(512, (int)new FileInfo(deviceInfoPath).Length) : 512;
                var buffer = new byte[existingLen];
                var nameBytes = System.Text.Encoding.Unicode.GetBytes(trimmed);
                var copyLen = Math.Min(nameBytes.Length, buffer.Length - 2);
                Array.Copy(nameBytes, 0, buffer, 0, copyLen);
                File.WriteAllBytes(deviceInfoPath, buffer);
                updatedAny = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The volume label may still take the name. The caller reports failure only when neither did.
            Debug.WriteLine($"iPod DeviceInfo could not be written: {ex.Message}");
        }

        try
        {
            var drive = new DriveInfo(rootPath);
            if (drive.IsReady && trimmed.Length <= 11)
            {
                drive.VolumeLabel = trimmed;
                updatedAny = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Debug.WriteLine($"Volume label could not be changed: {ex.Message}");
        }

        return updatedAny;
    }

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

    private static AppleDeviceMediaItem ToMediaItem(AppleDeviceMediaEntry entry, string fullPath)
    {
        var subtitle = entry.Category switch
        {
            AppleDeviceMediaCategory.TvShow => string.Join(" · ", new[] { entry.ShowName, entry.Artist }.Where(s => !string.IsNullOrWhiteSpace(s))),
            _ => string.Join(" · ", new[] { entry.Artist, entry.Album }.Where(s => !string.IsNullOrWhiteSpace(s))),
        };

        return new AppleDeviceMediaItem(entry.Title, subtitle, FormatDuration(entry.Duration), fullPath, null, entry.Category);
    }

    private static AppleDeviceMediaItem ReadTagLibItem(string filePath, AppleDeviceMediaCategory category)
    {
        var title = Path.GetFileNameWithoutExtension(filePath);
        var subtitle = string.Empty;
        var duration = TimeSpan.Zero;

        try
        {
            using var tagFile = TagLib.File.Create(filePath);
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Title)) title = tagFile.Tag.Title;
            var artist = tagFile.Tag.FirstPerformer ?? tagFile.Tag.FirstAlbumArtist ?? string.Empty;
            var album = tagFile.Tag.Album ?? string.Empty;
            subtitle = string.Join(" · ", new[] { artist, album }.Where(s => !string.IsNullOrWhiteSpace(s)));
            duration = tagFile.Properties.Duration;
        }
        catch (Exception ex)
        {
            // Kept broad: TagLib throws many types on damaged files. The file is listed by its name.
            Debug.WriteLine($"Tags of {filePath} could not be read: {ex.Message}");
        }

        return new AppleDeviceMediaItem(title, subtitle, FormatDuration(duration), filePath, null, category);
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

    private static IEnumerable<string> EnumerateFilesSafe(string root, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // Skips a folder that is gone or protected.
            foreach (var f in files) yield return f;

            string[] dirs;
            try { dirs = Directory.GetDirectories(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // Skips a folder that is gone or protected.
            foreach (var d in dirs) stack.Push(d);
        }
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds < 1 ? string.Empty
        : duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss")
        : duration.ToString(@"m\:ss");

    internal static string? SafeReadAllText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // Read as a file the device does not have.
    }
}
