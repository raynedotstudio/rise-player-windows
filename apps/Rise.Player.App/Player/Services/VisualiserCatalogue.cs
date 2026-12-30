using System;
using System.IO;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

/// <summary>The presets there are to download. The list is part of the app, so that it can be looked through offline.</summary>
internal static class VisualiserCatalogue
{
    private static Task<PresetCatalogue>? all;

    internal static Task<PresetCatalogue> AllAsync() => all ??= Task.Run(() =>
        new PresetCatalogue(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Visualisers", "catalogue.txt"))));
}
