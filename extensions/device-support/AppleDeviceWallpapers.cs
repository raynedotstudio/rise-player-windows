using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

// The wallpapers shown behind the details of an iOS device whose own cannot be read. The one for its iOS version is
// picked by name (17.png, 18pad.png) in native/rise-core/src/devices/wallpapers.rs.
internal static class AppleDeviceWallpapers
{
    internal const string FolderName = "wallpapers";

    private static readonly Lazy<string?> BundledFolder = new(FindBundledFolder);

    public static async Task<string?> ResolveBundledAsync(DeviceCore core, string version, bool isPad)
    {
        if (BundledFolder.Value is not { } folder) return null;
        var names = new DirectoryInfo(folder).EnumerateFiles().Select(file => file.Name).ToList();
        return await core.PickWallpaperAsync(names, version, isPad) is { } name ? Path.Combine(folder, name) : null;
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
