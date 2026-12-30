using System;
using System.IO;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;

namespace Rise.App.Player.Services;

/// <summary>Where the files of the listener's visualisers are, and the pictures of them.</summary>
internal static class VisualiserLibrary
{
    private const string ExtensionId = "risems-ex-visualiser";

    internal static VisualiserShelf Shelf { get; } = new(
        ExtensionStore.Packages.DataFolder(ExtensionId),
        Path.Combine(AppFolders.Here.Data, "visualisers"));

    static VisualiserLibrary() => _ = Task.Run(Shelf.Tidy);
}
