using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

// Wallpapers shown behind an iOS device's details. The device's own is used when it can be read; otherwise a bundled
// one for its iOS version. Bundled files are named by iOS major version, suffixed "pad" or "phonetouch" when iPads and
// iPhones / iPod touches differ (17.png, 18pad.png, 18phonetouch.png).
internal static class AppleDeviceWallpapers
{
    private const string FolderName = "wallpapers";
    private const string PadKind = "pad";
    private const string PhoneTouchKind = "phonetouch";
    private const int CachedWallpaperLimit = 4;

    private sealed record Wallpaper(string Path, int Major, string Kind);

    private static readonly Lazy<IReadOnlyList<Wallpaper>> Bundled = new(LoadBundled);

    // The bundled wallpaper for this iOS version, or the newest older one when Apple shipped none for it
    // (iOS 19 to 25 did not exist). Versions older than every bundled wallpaper get the oldest.
    public static string? ResolveBundled(string? softwareVersion, bool isPad)
    {
        var kind = isPad ? PadKind : PhoneTouchKind;
        var major = ParseMajor(softwareVersion);
        var candidates = Bundled.Value.Where(w => w.Kind.Length == 0 || w.Kind == kind).ToList();
        // A device-specific file wins over a shared one of the same version.
        var match = candidates.Where(w => w.Major <= major).MaxBy(w => (w.Major, w.Kind.Length > 0))
            ?? candidates.MinBy(w => (w.Major, w.Kind.Length == 0));
        return match?.Path;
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

    // An unknown version is treated as the newest, since only current devices fail to report one.
    private static int ParseMajor(string? version)
    {
        var major = version?.Split('.')[0];
        return int.TryParse(major, out var value) ? value : int.MaxValue;
    }

    private static IReadOnlyList<Wallpaper> LoadBundled()
    {
        if (FindBundledFolder() is not { } folder) return [];
        var wallpapers = new List<Wallpaper>();
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var digits = name.TakeWhile(char.IsAsciiDigit).Count();
            if (digits > 0 && int.TryParse(name[..digits], out var major))
                wallpapers.Add(new Wallpaper(path, major, name[digits..].ToLowerInvariant()));
        }
        return wallpapers;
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
