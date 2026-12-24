using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

// Wallpapers shown behind an iOS device's details. The device's own is used when it can be read; otherwise a bundled
// one for its iOS version, which native/rise-core/src/devices/wallpapers.rs picks by name (17.png, 18pad.png).
internal static class AppleDeviceWallpapers
{
    private const string FolderName = "wallpapers";
    private const int CachedWallpaperLimit = 4;

    private static readonly Lazy<string?> BundledFolder = new(FindBundledFolder);

    public static async Task<string?> ResolveBundledAsync(DeviceCore core, string version, bool isPad)
    {
        if (BundledFolder.Value is not { } folder) return null;
        var names = new DirectoryInfo(folder).EnumerateFiles().Select(file => file.Name).ToList();
        return await core.PickWallpaperAsync(names, version, isPad) is { } name ? Path.Combine(folder, name) : null;
    }

    // Writes the device's wallpaper to the cache so it can be shown and sampled like a bundled one. Named by content,
    // so a changed wallpaper gets a new file rather than a stale cached image.
    public static async Task<string?> CacheDeviceWallpaperAsync(byte[]? png, string dataFolder)
    {
        if (png is not { Length: > 0 }) return null;
        try
        {
            var folder = Path.Combine(dataFolder, FolderName);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(png))[..16] + ".png");
            if (File.Exists(path))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            else
                await File.WriteAllBytesAsync(path, png);
            PruneCache(folder, keep: path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A bundled wallpaper stands in when this one cannot be stored.
            Debug.WriteLine($"Device wallpaper could not be cached: {ex.Message}");
            return null;
        }
    }

    // Keeps the most recently used wallpapers, one per device connected lately, and drops the rest.
    private static void PruneCache(string folder, string keep)
    {
        var stale = new DirectoryInfo(folder).EnumerateFiles("*.png")
            .Where(file => !string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Skip(CachedWallpaperLimit - 1);
        foreach (var file in stale)
        {
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still shown by a page, most likely. The next prune tries it again.
                Debug.WriteLine($"Old wallpaper could not be deleted: {ex.Message}");
            }
        }
    }

    // Packaged, the folder sits at the package root beside the arch folders; in a development build it is beside the DLL.
    private static string? FindBundledFolder()
    {
        var asmDir = Path.GetDirectoryName(typeof(AppleDeviceWallpapers).Assembly.Location);
        if (string.IsNullOrEmpty(asmDir)) return null;

        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(asmDir, "..", "..", FolderName)),
            Path.Combine(asmDir, FolderName),
        ];
        return candidates.FirstOrDefault(Directory.Exists);
    }
}
