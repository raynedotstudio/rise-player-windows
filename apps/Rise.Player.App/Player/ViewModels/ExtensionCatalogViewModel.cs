using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

// Shared catalogue and local install flows for Settings and the welcome screen.
internal sealed partial class ExtensionCatalogViewModel : ObservableObject
{
    private readonly PlayerViewModel player;

    public ExtensionCatalogViewModel(PlayerViewModel player)
    {
        this.player = player;
    }

    // Catalogue packages that are missing or newer than the installed copy.
    public async Task<IReadOnlyList<CatalogEntry>> GetInstallableAsync()
    {
        var entries = await ExtensionStore.FetchCatalogAsync();
        var installed = ExtensionStore.InstalledVersions();
        return entries
            .Where(entry => !installed.TryGetValue(entry.Id, out var current)
                || ExtensionStore.IsNewerVersion(entry.Version, current))
            .ToList();
    }

    public static string CatalogLabel(CatalogEntry entry) =>
        string.IsNullOrEmpty(entry.Version) ? entry.Name : $"{entry.Name} {entry.Version}";

    public Task InstallFromCatalogAsync(CatalogEntry entry) => player.InstallFromCatalogAsync(entry);

    // Runs a page action that may fail, showing any failure in the error banner.
    public void Run(Func<Task> action) => player.Run(action);

    // Reads a picked package and reports an invalid one. Returns the manifest, or null after setting the error.
    public ExtensionManifest? ReadLocalPackage(string path)
    {
        var manifest = ExtensionStore.ReadLocalPackage(path);
        if (manifest == null) player.Error = Strings.Get("Settings_InvalidPackage.Text");
        return manifest;
    }

    public void InstallLocalExtension(string path) => player.InstallLocalExtension(path);

    // Picks a local package, confirms it with the user, and installs it. Used by Settings and the welcome screen.
    public async Task ImportLocalAsync(Func<string, string, Task<bool>> confirmInstall)
    {
        var path = await ExtensionStore.PickPackageAsync(App.CurrentWindowHandle);
        if (path == null) return;
        var manifest = ReadLocalPackage(path);
        if (manifest == null) return;
        if (!await confirmInstall(manifest.Name, manifest.Version)) return;
        InstallLocalExtension(path);
    }

    public bool RemoveExtension(string id, string name) => player.RemoveExtension(id, name);
}
