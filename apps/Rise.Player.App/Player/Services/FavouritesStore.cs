using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>The songs in the favourites playlist, kept at hand so that menus and filters need not read its file.</summary>
internal static class FavouritesStore
{
    // Favourites_Name in each language the app comes in.
    private static readonly string[] OwnNames = ["Favourites", "Favorites", "Favoritos"];

    private static IUiDispatcher? dispatcher;
    private static CancellationTokenSource? following;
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
                var favourites = PlaylistStore.Instance.Favourites(name);
                // It keeps the name it was made with, so it follows the app's language unless the listener named it.
                if (favourites.Name != name && OwnNames.Contains(favourites.Name)) PlaylistStore.Instance.Rename(favourites, name);
                Reload();
            }
            catch (Exception ex)
            {
                AppLog.Append("settings.log", $"Could not open the favourites: {ex}");
            }
            uiDispatcher.Enqueue(() =>
            {
                StreamingLibraryStore.Changed += (_, _) => Follow();
                StreamingSessionStore.SessionChanged += (_, _) => uiDispatcher.Enqueue(Follow);
                Follow();
            });
        });
    }

    // The songs liked on the streaming services are among the favourites. Call on the UI thread.
    private static void Follow()
    {
        // With streaming off they stay as they are.
        if (!PlayerSettingsStore.Instance.StreamingEnabled) return;
        following?.Cancel();
        var cts = following = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                var liked = await StreamingShell.Client.LikedSongsAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                if (PlaylistStore.Instance.FollowFavourites(liked)) Reload();
            }
            catch (OperationCanceledException)
            {
                // A later change is being followed.
            }
            catch (Exception ex)
            {
                AppLog.Append("streaming.log", $"Could not add the liked songs to the favourites: {ex.Message}");
            }
        });
    }

    internal static bool ContainsAll(IReadOnlyCollection<PlaylistSong> songs) =>
        songs.Count > 0 && songs.All(song => paths.Contains(song.Path));

    /// <summary>Gives how many were not there yet. Can throw <see cref="RiseCoreException"/>, whose message can be shown.</summary>
    internal static Task<int> AddAsync(IEnumerable<PlaylistSong> songs) => Task.Run(() =>
    {
        var added = PlaylistStore.Instance.AddFavourites(songs.ToArray());
        Reload();
        return added;
    });

    internal static Task RemoveAsync(IEnumerable<PlaylistSong> songs) => Task.Run(() =>
    {
        PlaylistStore.Instance.RemoveFavourites(songs.Select(song => song.Path).ToArray());
        Reload();
    });

    /// <summary>Reads the playlist again after its file was changed another way. Not for the UI thread.</summary>
    internal static void Reload()
    {
        Name(PlaylistStore.Instance.SongDetails());
        paths = new HashSet<string>(PlaylistStore.Instance.FavouritePaths(), StringComparer.OrdinalIgnoreCase);
        dispatcher?.Enqueue(() => Changed?.Invoke(null, EventArgs.Empty));
    }

    /// <summary>
    /// Says what the streamed songs of any playlist are called. Those that are not in the library are known only by what
    /// was noted when they were added.
    /// </summary>
    internal static void Name(IEnumerable<PlaylistSong> songs) => StreamingShell.Client.NoteSongs(songs);

    /// <summary>The favourites by name, for Smart queue.</summary>
    internal static async Task<IReadOnlyList<NamedSong>> NamesAsync(RiseHubCatalog? catalog) => await StreamingShell.Client.NamesOfAsync(catalog, paths);
}
