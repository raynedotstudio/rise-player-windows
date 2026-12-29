using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Rise.Visualiser;

/// <summary>A preset to choose. The id is the file's name, which stays the same between starts.</summary>
internal sealed record Preset(string Id, string Name, string Path);

/// <summary>
/// The listener's .milk and .avs presets, which are all the files in one folder, and the presets that came in this
/// extension's package. Remembers which one was chosen.
/// </summary>
internal sealed class PresetStore
{
    private const string FolderName = "Visualisers";
    private static readonly string[] SupportedExtensions = [".milk", ".avs"];

    private readonly string folder;
    private readonly string choiceFile;
    private string? chosenId;

    internal PresetStore(string dataFolder)
    {
        // Beside the folder of every extension's data, so the listener finds it and it stays when the extension is removed.
        folder = Path.GetFullPath(Path.Combine(dataFolder, "..", "..", FolderName));
        choiceFile = Path.Combine(dataFolder, "chosen-preset.txt");
        Directory.CreateDirectory(folder);
        try { chosenId = File.ReadAllText(choiceFile).Trim(); }
        catch (IOException) { }
        MoveFrom(Path.Combine(dataFolder, FolderName));
    }

    internal Preset[] All() =>
    [
        .. Packaged(),
        .. new DirectoryInfo(folder).EnumerateFiles().Where(file => IsSupported(file.Name))
            .Select(file => new Preset(file.Name, Path.GetFileNameWithoutExtension(file.Name), file.FullName))
            .OrderBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>The chosen preset, or the first one when that is gone. Null when there are none.</summary>
    internal Preset? Chosen(Preset[] all) => Find(all, chosenId) ?? all.FirstOrDefault();

    internal Preset? Choose(string id)
    {
        if (Find(All(), id) is not { } preset) return null;
        Remember(preset.Id);
        return preset;
    }

    /// <summary>Copies a file into the folder and chooses it. Null when it is no preset.</summary>
    internal Preset? Import(string source)
    {
        if (!IsSupported(source)) return null;
        var target = SamePath(Path.GetDirectoryName(source) ?? "", folder) ? source : FreePath(source);
        if (!File.Exists(target)) File.Copy(source, target);
        return Choose(Path.GetFileName(target));
    }

    // Where a file goes without replacing another preset of the same name. The same preset is kept once.
    private string FreePath(string source)
    {
        var name = Path.GetFileNameWithoutExtension(source);
        var extension = Path.GetExtension(source);
        var content = File.ReadAllBytes(source);
        for (var number = 1; ; number++)
        {
            var target = Path.Combine(folder, number == 1 ? name + extension : $"{name} ({number}){extension}");
            if (!File.Exists(target) || File.ReadAllBytes(target).AsSpan().SequenceEqual(content)) return target;
        }
    }

    // Versions before 0.4 kept the one preset there was in the extension's data.
    private void MoveFrom(string oldFolder)
    {
        if (!Directory.Exists(oldFolder)) return;
        try
        {
            foreach (var old in Directory.EnumerateFiles(oldFolder).Where(IsSupported).ToArray())
            {
                var target = FreePath(old);
                File.Move(old, target, overwrite: true);
                if (string.IsNullOrEmpty(chosenId)) Remember(Path.GetFileName(target));
            }
            if (!Directory.EnumerateFileSystemEntries(oldFolder).Any()) Directory.Delete(oldFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start.
            Debug.WriteLine($"Could not move the presets out of '{oldFolder}': {ex}");
        }
    }

    // The visualiser of iTunes, in packages the listener made with native/rise-magnetosphere/get.ps1.
    private static IEnumerable<Preset> Packaged()
    {
        const string name = "Magnetosphere";
        var package = Path.GetDirectoryName(typeof(PresetStore).Assembly.Location);
        // The code is in arch\win-arm64 or the like.
        while (!string.IsNullOrEmpty(package) && !File.Exists(Path.Combine(package, "manifest.json")))
            package = Path.GetDirectoryName(package);
        if (string.IsNullOrEmpty(package)) yield break;
        var component = Path.Combine(package, name, "VisualizerService");
        if (File.Exists(component)) yield return new Preset(name, name, component);
    }

    private void Remember(string id)
    {
        chosenId = id;
        try { File.WriteAllText(choiceFile, id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine($"Could not save the chosen preset: {ex}"); }
    }

    private static Preset? Find(IEnumerable<Preset> all, string? id) =>
        all.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase));

    private static bool SamePath(string a, string b) =>
        a.Length > 0 && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
