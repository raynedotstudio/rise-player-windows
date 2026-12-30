using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

/// <summary>A preset that can be downloaded.</summary>
/// <param name="Path">Where it is in its collection.</param>
/// <param name="IsAvs">Whether it is one of Winamp's AVS presets, rather than of MilkDrop.</param>
internal sealed record OnlineVisualiser(string Path, bool IsAvs)
{
    // Its files move and go when their authors ask for it, so they are asked for by name and not kept here.
    private const string MilkDrop = "https://raw.githubusercontent.com/projectM-visualizer/presets-cream-of-the-crop/master/";
    private const string Avs = "https://raw.githubusercontent.com/aidinabedi/avs4unity/HEAD/";

    /// <summary>The kind of picture it makes, as its collection sorts them.</summary>
    internal string Category => IsAvs ? VisualiserCatalogue.AvsCategory : Path[..Path.IndexOf('/')];

    /// <summary>What the file is called once it is here, which is also the id of the preset.</summary>
    internal string FileName { get; } = Safe(Path[(Path.LastIndexOf('/') + 1)..]);

    internal string Url => (IsAvs ? Avs : MilkDrop) + string.Join('/', Path.Split('/').Select(Uri.EscapeDataString));

    private static string Safe(string name) => string.Join('_', name.Split(System.IO.Path.GetInvalidFileNameChars()));
}

/// <summary>
/// The presets there are to download: projectM's collection for MilkDrop, and the ones that came with Winamp for AVS. The
/// list is part of the app, so that it can be looked through without asking a server for all of it.
/// </summary>
internal static class VisualiserCatalogue
{
    internal const string AvsCategory = "Avs";

    internal static readonly string[] Categories =
        ["Dancer", "Drawing", "Fractal", "Geometric", "Hypnotic", "Particles", "Reaction", "Sparkle", "Supernova", "Waveform", AvsCategory];

    private static Task<IReadOnlyList<OnlineVisualiser>>? all;

    internal static Task<IReadOnlyList<OnlineVisualiser>> AllAsync() => all ??= Task.Run(Read);

    // A line that starts with a slash names the folder of the files after it.
    private static IReadOnlyList<OnlineVisualiser> Read()
    {
        var found = new List<OnlineVisualiser>();
        var (folder, isAvs) = ("", false);
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Assets", "Visualisers", "catalogue.txt")))
        {
            if (line.StartsWith('/'))
            {
                var kind = line.IndexOf('/', 1);
                isAvs = line[1..kind] == "avs";
                folder = line[(kind + 1)..] + "/";
            }
            else if (line.Length > 0)
            {
                found.Add(new OnlineVisualiser(folder + line, isAvs));
            }
        }
        return found;
    }
}
