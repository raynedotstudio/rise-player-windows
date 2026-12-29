using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// The menu items that say how much songs are liked: Add to favourites, Suggest less and Never suggest. Each acts on all
/// the songs of an album, artist or playlist.
/// </summary>
internal static class SongTasteMenu
{
    internal static void AddTo(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, IContentHubHost host)
    {
        var canKeep = EntrySongs.CanKeep(entry.Paths);
        var canSuggest = !entry.IsVideo && entry.Paths.Count > 0 && entry.Paths.All(CanSuggest);
        if (!canKeep && !canSuggest) return;
        var songs = EntrySongs.Known(entry, host);
        if (canKeep) items.Add(FavouriteItem(entry, songs, host));
        if (!canSuggest) return;
        var said = songs is { Count: > 0 } ? SuggestionStore.SaidOf(songs.Select(Named)) : null;
        foreach (var suggest in new[] { Suggest.Less, Suggest.Never })
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = Strings.Get($"Menu_Suggest_{suggest}"),
                Icon = MenuIcons.Create(suggest == Suggest.Less ? Icons.SuggestLess : Icons.SuggestNever),
                IsChecked = said == suggest,
            };
            // Clicking has already turned it over.
            item.Click += (_, _) => host.Run(() => SetSuggestAsync(entry, item.IsChecked ? suggest : Suggest.Normally, host));
            items.Add(item);
        }
    }

    /// <summary>For the Add to menus, which need nothing but the favourites.</summary>
    internal static void AddFavouriteTo(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, IContentHubHost host)
    {
        if (EntrySongs.CanKeep(entry.Paths)) items.Add(FavouriteItem(entry, EntrySongs.Known(entry, host), host));
    }

    private static MenuFlyoutItem FavouriteItem(LibraryHubEntry entry, IReadOnlyList<PlaylistSong>? songs, IContentHubHost host) =>
        songs is not null && IsFavourite(entry, songs)
            ? MenuIcons.Item(Strings.Get("Menu_RemoveFromFavourites"), Icons.FavouriteRemove, () => host.Run(async () =>
            {
                await FavouritesStore.RemoveAsync(entry.Paths.Count == 1 ? [.. songs, .. entry.Elsewhere.Select(path => songs[0] with { Path = path })] : songs);
                host.ShowStatusNotice(Strings.Get("Favourites_Removed"), Icons.FavouriteRemove);
            }))
            : MenuIcons.Item(Strings.Get("Menu_AddToFavourites"), Icons.Favourite, () => host.Run(async () =>
            {
                if (await EntrySongs.OfAsync(entry, host, all: true) is not { } all) return;
                await FavouritesStore.AddAsync(all);
                host.ShowStatusNotice(Strings.Get("Favourites_Added"), Icons.Favourite);
            }));

    // Whichever of a song's copies was marked, the song is a favourite.
    private static bool IsFavourite(LibraryHubEntry entry, IReadOnlyList<PlaylistSong> songs) =>
        FavouritesStore.ContainsAll(songs) || (entry.Paths.Count == 1 && songs.Count == 1 && entry.Elsewhere.Any(FavouritesStore.Paths.Contains));

    private static async Task SetSuggestAsync(LibraryHubEntry entry, Suggest suggest, IContentHubHost host)
    {
        if (await EntrySongs.OfAsync(entry, host, all: false) is not { } songs) return;
        SuggestionStore.Set(songs.Select(Named), suggest);
        host.ShowStatusNotice(Strings.Format($"Suggest_Said_{suggest}", entry.Title), Icons.Shuffle);
    }

    private static NamedSong Named(PlaylistSong song) => new(song.Path, song.Title, song.Artist);

    // Discs and radio have no songs that Smart queue could come up with.
    private static bool CanSuggest(string path) =>
        !MediaSource.IsDisc(path) && !AppleMusicTrackUri.TryGetStationId(path, out _) &&
        (!MediaSource.IsOnline(path) || MediaSource.PlaysInService(path) || MediaSource.IsYouTube(path) || EntrySongs.IsServiceMusic(path));
}
