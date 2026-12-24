using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Extensions;

namespace Rise.App.Player.ViewModels;

// One row on the Extensions page: an installed extension, or a catalogue package that is not installed yet.
public sealed class ExtensionListItem
{
    internal ExtensionListItem(string id, string name, string version, string? glyph, string? iconPath, bool isInstalled, CatalogEntry? catalogEntry)
    {
        Id = id;
        Name = name;
        Version = version;
        Glyph = ExtensionPackages.Glyph(glyph);
        IconPath = iconPath;
        IsInstalled = isInstalled;
        CatalogEntry = catalogEntry;
    }

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string? Glyph { get; }
    public string? IconPath { get; }
    public bool IsInstalled { get; }
    internal CatalogEntry? CatalogEntry { get; }
    public bool HasIconPath => IconPath is not null;
    public ImageSource? IconSource => ExtensionIcons.FromPath(IconPath);
    public Visibility IconPathVisibility => HasIconPath ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisibility => Glyph is null || HasIconPath ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InstallVisibility => !IsInstalled && CatalogEntry is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => IsInstalled ? Visibility.Visible : Visibility.Collapsed;
}

// Lists installed and available extensions for the Extensions settings page.
internal sealed partial class ExtensionsSettingsViewModel : ObservableObject
{
    private readonly ExtensionCatalogViewModel catalog;

    public ExtensionsSettingsViewModel(ExtensionCatalogViewModel catalog)
    {
        this.catalog = catalog;
    }

    public ObservableCollection<ExtensionListItem> Extensions { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(LoadingVisibility));

    // Rebuilds the list from the installed extensions plus the catalogue, without blocking the UI thread.
    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var installed = await Task.Run(ExtensionStore.Packages.Installed);
            var available = await catalog.GetInstallableAsync();
            var items = installed
                .Select(m => new ExtensionListItem(m.Id, m.Name, m.Version, m.Glyph, m.Icon, isInstalled: true, catalogEntry: null))
                .Concat(available
                    .Where(entry => installed.All(m => !string.Equals(m.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                    .Select(entry => new ExtensionListItem(entry.Id, entry.Name, entry.Version, entry.Glyph, entry.Icon, isInstalled: false, catalogEntry: entry)))
                .OrderBy(item => item.Name)
                .ToList();

            Extensions.Clear();
            foreach (var item in items) Extensions.Add(item);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task InstallAsync(ExtensionListItem item)
    {
        if (item.CatalogEntry is null) return;
        await catalog.InstallFromCatalogAsync(item.CatalogEntry);
        await RefreshAsync();
    }

    // Runs a page action that may fail, showing any failure in the error banner.
    public void Run(Func<Task> action) => catalog.Run(action);

    // Exposed so the page can pass it to the confirm dialog, which removes through it.
    internal ExtensionCatalogViewModel Catalog => catalog;
}
