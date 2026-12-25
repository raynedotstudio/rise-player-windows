using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>The songs in the favourites playlist, kept at hand so that menus and filters need not read its file.</summary>
internal static class FavouritesStore
{
    private static IUiDispatcher? dispatcher;
    private static volatile IReadOnlySet<string> paths = new HashSet<string>();

    /// <summary>Raised on the UI thread after a song was added, moved or removed.</summary>
    internal static event EventHandler? Changed;

    internal static IReadOnlySet<string> Paths => paths;

    /// <summary>Makes the playlist when it is not there yet. Call once, on the UI thread, at startup.</summary>
    internal static void Start(IUiDispatcher uiDispatcher)
    {
        dispatcher = uiDispatcher;
        var name = Strings.Get("Favourites_Name");
        _ = Task.Run(() =>
        {
            try
            {
                PlaylistStore.Instance.Favourites(name);
                Reload();
            }
            catch (Exception ex)
            {
                AppLog.Append("settings.log", $"Could not open the favourites: {ex}");
            }
        });
    }

    internal static bool ContainsAll(IReadOnlyCollection<Favourite> songs) =>
        songs.Count > 0 && songs.All(song => paths.Contains(song.Path));

    /// <summary>Gives how many were not there yet. Can throw <see cref="RiseCoreException"/>, whose message can be shown.</summary>
    internal static Task<int> AddAsync(IEnumerable<Favourite> songs) => Task.Run(() =>
    {
        var added = PlaylistStore.Instance.AddFavourites(songs.ToArray());
        Reload();
        return added;
    });

    internal static Task RemoveAsync(IEnumerable<Favourite> songs) => Task.Run(() =>
    {
        PlaylistStore.Instance.RemoveFavourites(songs.Select(song => song.Path).ToArray());
        Reload();
    });

    /// <summary>Reads the playlist again after its file was changed another way. Not for the UI thread.</summary>
    internal static void Reload()
    {
        // Songs that are not in the library are known only by what was noted when they were added.
        foreach (var song in PlaylistStore.Instance.FavouriteDetails())
        {
            if (StreamingShell.Client.TrackDetails(song.Path) is not null) continue;
            StreamingShell.Client.SetTrackDetails(song.Path, new RemoteTrackInfo(song.Title, song.Artist, song.Album, song.ArtworkUrl)
            {
                Duration = TimeSpan.FromMilliseconds(song.DurationMs),
            });
        }
        paths = new HashSet<string>(PlaylistStore.Instance.FavouritePaths(), StringComparer.OrdinalIgnoreCase);
        dispatcher?.Enqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    /// <summary>The favourites by name, for Smart queue. Not for the UI thread.</summary>
    internal static IReadOnlyList<NamedSong> Names(RiseHubCatalog? catalog)
    {
        var all = paths.ToArray();
        var rows = catalog?.RowsForPaths(all).ToDictionary(row => row.Paths[0], StringComparer.OrdinalIgnoreCase) ?? [];
        return Array.ConvertAll(all, path =>
        {
            if (rows.GetValueOrDefault(path) is { ModifiedMs: not 0 } row) return new NamedSong(path, row.Title, row.Artist);
            return StreamingShell.Client.TrackDetails(path) is { } known
                ? new NamedSong(path, known.Title, known.Artist)
                : new NamedSong(path, Path.GetFileNameWithoutExtension(path), "");
        });
    }
}
