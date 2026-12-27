using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rise.Amm;

/// <summary>The properties of a song or a video.</summary>
public sealed class PropertiesWindow : PropertiesShell
{
    private const int SongWidth = 380;
    private const int VideoWidth = 440;

    public PropertiesWindow(
        MediaTagData data,
        AmmHostServices host,
        Func<MediaTagUpdate, Task<(bool Success, string? Error)>> saveAsync,
        bool lyricsAvailable)
        : this(new SongPropertiesViewModel(data, host, saveAsync, lyricsAvailable), host, lyricsAvailable)
    {
    }

    private PropertiesWindow(SongPropertiesViewModel vm, AmmHostServices host, bool lyricsAvailable)
        : base(vm, host, ResourceStrings.Get("Properties_Title"), vm.IsVideo ? VideoWidth : SongWidth, Tabs(vm, lyricsAvailable))
    {
        if (vm.IsVideo) _ = vm.InspectAsync();
    }

    private static IEnumerable<PropertiesTab> Tabs(SongPropertiesViewModel vm, bool lyricsAvailable)
    {
        yield return new(ResourceStrings.Get("Properties_Tab_Details"), "\uE946", () => vm.IsVideo ? new VideoDetailsPage(vm) : new SongDetailsPage(vm));
        if (vm.IsVideo) yield return new(ResourceStrings.Get("Properties_Tab_Media"), "\uE714", () => new VideoMediaPage(vm));
        if (lyricsAvailable && vm.SupportsEmbeddedLyrics) yield return new(ResourceStrings.Get("Properties_Tab_Lyrics"), "\uF12E", () => new SongLyricsPage(vm));
        yield return new(ResourceStrings.Get("Properties_Tab_File"), "\uE130", () => new SongFilePage(vm));
    }
}
