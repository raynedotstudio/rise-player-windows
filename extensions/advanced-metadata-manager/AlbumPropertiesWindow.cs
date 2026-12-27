using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>The properties of an album, which are those of its songs together.</summary>
public sealed class AlbumPropertiesWindow : PropertiesShell
{
    private const int Width = 440;

    public AlbumPropertiesWindow(AlbumTags album, AmmHostServices host, Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync)
        : this(new AlbumPropertiesViewModel(album, host, saveAsync), host)
    {
    }

    private AlbumPropertiesWindow(AlbumPropertiesViewModel vm, AmmHostServices host)
        : base(vm, host, ResourceStrings.Get("Album_Properties_Title"), Width, Tabs(vm))
    {
    }

    private static IEnumerable<PropertiesTab> Tabs(AlbumPropertiesViewModel vm)
    {
        yield return new(ResourceStrings.Get("Properties_Tab_Details"), "\uE946", () => new AlbumDetailsPage(vm));
        yield return new(ResourceStrings.Get("Album_Tab_Songs"), "\uE8D6", () => new AlbumSongsPage(vm));
        yield return new(ResourceStrings.Get("Album_Tab_Files"), "\uE130", () => new AlbumFilesPage(vm));
    }
}
