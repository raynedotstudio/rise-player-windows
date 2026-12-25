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
    // The songs of the service albums and playlists asked for so far, so that a menu can offer to take back what was
    // said. Used on the UI thread only.
    private static readonly Dictionary<string, IReadOnlyList<Favourite>> SongsOfLinks = new(StringComparer.Ordinal);

    internal static void AddTo(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, IContentHubHost host)
    {
        var canKeep = CanKeep(entry.Paths);
        var canSuggest = !entry.IsVideo && entry.Paths.Count > 0 && entry.Paths.All(CanSuggest);
        if (!canKeep && !canSuggest) return;
        var songs = Known(entry, host);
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
        if (CanKeep(entry.Paths)) items.Add(FavouriteItem(entry, Known(entry, host), host));
    }

    private static MenuFlyoutItem FavouriteItem(LibraryHubEntry entry, IReadOnlyList<Favourite>? songs, IContentHubHost host) =>
        songs is not null && FavouritesStore.ContainsAll(songs)
            ? MenuIcons.Item(Strings.Get("Menu_RemoveFromFavourites"), Icons.FavouriteRemove, () => host.Run(async () =>
            {
                await FavouritesStore.RemoveAsync(songs);
                host.ShowStatusNotice(Strings.Get("Favourites_Removed"), Icons.FavouriteRemove);
            }))
            : MenuIcons.Item(Strings.Get("Menu_AddToFavourites"), Icons.Favourite, () => host.Run(async () =>
            {
                if (await SongsOfAsync(entry, host) is not { Count: > 0 } all) return;
                await FavouritesStore.AddAsync(all);
                host.ShowStatusNotice(Strings.Get("Favourites_Added"), Icons.Favourite);
            }));

    private static async Task SetSuggestAsync(LibraryHubEntry entry, Suggest suggest, IContentHubHost host)
    {
        if (await SongsOfAsync(entry, host) is not { Count: > 0 } songs) return;
        SuggestionStore.Set(songs.Select(Named), suggest);
        host.ShowStatusNotice(Strings.Format($"Suggest_Said_{suggest}", entry.Title), Icons.Shuffle);
    }

    private static NamedSong Named(Favourite song) => new(song.Path, song.Title, song.Artist);

    // The favourites are a playlist, which can hold files, and the songs a service's own player plays.
    private static bool CanKeep(IReadOnlyList<string> paths) => paths.Count > 0 && paths.All(path =>
        MediaSource.Allows(path, MediaActions.AddToPlaylist) || MediaSource.PlaysInService(path) || IsServiceMusic(path));

    // Discs and radio have no songs that Smart queue could come up with.
    private static bool CanSuggest(string path) =>
        !MediaSource.IsDisc(path) && !AppleMusicTrackUri.TryGetStationId(path, out _) &&
        (!MediaSource.IsOnline(path) || MediaSource.PlaysInService(path) || MediaSource.IsYouTube(path) || IsServiceMusic(path));

    // A link to a song, album or playlist. An artist or a station is not a list of songs.
    private static bool IsServiceMusic(string path) =>
        StreamingItemRef.TryParse(path, out var item) ? item.Kind != StreamingRefKind.Artist
        : AppleMusicLink.TryParse(path, out var link) ? link.Kind == AppleMusicLinkKind.Playlist
        : SpotifyLinkParser.IsSpotifyUrl(path);

    // The songs as far as they are known without asking a service; null when it has to be asked.
    private static IReadOnlyList<Favourite>? Known(LibraryHubEntry entry, IContentHubHost host)
    {
        if (SongsOfLinks.TryGetValue(string.Join('\n', entry.Paths), out var asked)) return asked;
        var paths = new List<string>(entry.Paths.Count);
        foreach (var path in entry.Paths)
        {
            if (StreamingItemRef.TryParse(path, out var item) && item.QueuePath is { } song) paths.Add(song);
            else if (IsServiceMusic(path)) return null;
            else paths.Add(path);
        }
        var rows = LibraryHubEntries.FromPaths(host.HubCatalog, paths);
        return rows.Select((row, i) =>
        {
            // Only the library's own rows have a date; the others are named after the file.
            if (row.Modified != default) return From(paths[i], row);
            if (paths.Count == 1) return From(paths[i], entry);
            return StreamingShell.Client.TrackDetails(paths[i]) is { } known
                ? new Favourite(paths[i], known.Title, known.Artist, known.Album, known.ArtworkUrl, (long)known.Duration.TotalMilliseconds)
                : From(paths[i], row);
        }).ToArray();
    }

    private static Favourite From(string path, LibraryHubEntry row) =>
        new(path, row.Title, row.Artist, row.Album, row.ArtworkUrl, (long)row.Duration.TotalMilliseconds);

    // Null after a failure, which is shown.
    private static async Task<IReadOnlyList<Favourite>?> SongsOfAsync(LibraryHubEntry entry, IContentHubHost host)
    {
        if (Known(entry, host) is { } known) return known;
        var key = string.Join('\n', entry.Paths);
        var songs = new List<Favourite>();
        foreach (var link in entry.Paths)
        {
            var collection = await StreamingService.Instance.ResolveCollectionAsync(link);
            if (collection.Error is { } error)
            {
                host.ShowStatusNotice(error);
                return null;
            }
            foreach (var track in collection.Tracks)
            {
                if (track.IsVideo || PathOf(track) is not { } path) continue;
                songs.Add(new Favourite(path, track.Title, track.Artist, track.Album, track.ArtworkUrl, (long)track.Duration.TotalMilliseconds));
            }
        }
        if (songs.Count > 0) SongsOfLinks[key] = songs;
        return songs;
    }

    private static string? PathOf(MusicTrack track) =>
        track.LibraryPath
        ?? (AppleMusicTrackUri.IsSongId(track.AppleMusicId) ? AppleMusicTrackUri.Create(track.AppleMusicId!) : null)
        ?? (SpotifyTrackUri.IsTrackId(track.SpotifyId) ? SpotifyTrackUri.Create(track.SpotifyId!) : null);
}
