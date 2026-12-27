using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>The properties of an album, which are those of its songs together.</summary>
public sealed class AlbumPropertiesWindow : PropertiesShell
{
    private readonly AlbumPropertiesViewModel vm;

    public AlbumPropertiesWindow(AlbumTags album, AmmHostServices host, Func<AlbumUpdate, Task<(bool Success, string? Error)>> saveAsync, Func<string, Task> openSong)
        : this(new AlbumPropertiesViewModel(album, host, saveAsync, openSong), host)
    {
    }

    private AlbumPropertiesWindow(AlbumPropertiesViewModel vm, AmmHostServices host)
        : base(vm, host, ResourceStrings.Get("Album_Properties_Title"), WindowIcon.Album, Tabs(vm))
    {
        this.vm = vm;
    }

    /// <summary>Shows what was saved to a song in its own window.</summary>
    public Task RefreshSongAsync(string path) => vm.RefreshSongAsync(path);

    private static IEnumerable<PropertiesTab> Tabs(AlbumPropertiesViewModel vm)
    {
        yield return new(ResourceStrings.Get("Properties_Tab_Details"), "\uE946", () => new AlbumDetailsPage(vm));
        yield return new(ResourceStrings.Get("Album_Tab_Songs"), "\uE8D6", () => new AlbumSongsPage(vm), ScrollsItself: true);
        yield return new(ResourceStrings.Get("Album_Tab_Files"), "\uE130", () => new AlbumFilesPage(vm));
    }
}
