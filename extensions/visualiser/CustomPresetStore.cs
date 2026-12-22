using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Visualiser;

// Owns the single imported .milk or .avs preset. Files are copied into the extension's data folder.
internal sealed class CustomPresetStore
{
    private static readonly string[] SupportedExtensions = [".milk", ".avs"];

    private readonly string folder;
    private string? activePath;

    internal CustomPresetStore(string dataFolder)
    {
        folder = Path.Combine(dataFolder, "Visualisers");
        Directory.CreateDirectory(folder);
    }

    internal string? ActivePath
    {
        get
        {
            if (activePath != null && File.Exists(activePath)) return activePath;
            activePath = Directory.EnumerateFiles(folder).FirstOrDefault(IsSupported);
            return activePath;
        }
    }

    // Copies the source into the store, replacing any earlier preset. Returns the stored path, or null if unsupported.
    internal string? Import(string source)
    {
        if (!IsSupported(source)) return null;

        // Copied before the old preset is deleted, so a failed copy does not leave the user without one.
        var dest = Path.Combine(folder, Path.GetFileName(source));
        if (!SamePath(source, dest)) File.Copy(source, dest, overwrite: true);

        foreach (var old in Directory.EnumerateFiles(folder).Where(file => IsSupported(file) && !SamePath(file, dest)).ToArray())
        {
            try { File.Delete(old); } catch (Exception ex) { Debug.WriteLine($"Could not delete old preset '{old}': {ex}"); }
        }

        activePath = dest;
        return dest;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    internal static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
